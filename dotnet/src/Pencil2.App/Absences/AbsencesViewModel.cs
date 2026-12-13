using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Absences;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

/// <summary>
/// Absence-students page model: CRUD list, medical-certificate range entry,
/// and bulk replace with the INCOMPLETE_COVERAGE confirm flow.
/// The cycle is resolved by the service from the session actor, never by the page.
/// Failures propagate to the guarded command sink; busy state always resets.
/// </summary>
public sealed class AbsencesViewModel : PageViewModel, IPageActivation
{
    private readonly AbsenceService _service;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly PilotSessionState? _pilotSession;
    private readonly IModuleAvailability? _availability;

    private string _schoolYear = string.Empty;
    private IReadOnlyList<AbsenceDto> _rows = [];
    private string? _statusMessage;

    public AbsencesViewModel(
        AbsenceService service, ICommandErrorSink errors, ISchoolYearProvider? schoolYears = null,
        INavigationService? navigation = null, IModuleAvailability? availability = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _service = service;
        _schoolYears = schoolYears;
        _availability = availability;
        _pilotSession = pilotSession;
        RefreshCommand = GuardedCommand(ct => RefreshAsync(ct));
        var openImport = GuardedCommand(
            ct => navigation?.NavigateAsync("settings-imports", ImportKind.Absences, ct) ?? Task.CompletedTask,
            () => navigation is not null && CanOpenImportCenter);
        OpenImportCommand = openImport;
        PilotImportAccess.Observe(_pilotSession, () =>
        {
            OnPropertyChanged(nameof(CanOpenImportCenter));
            openImport.NotifyCanExecuteChanged();
        }, PageToken);
        SaveSingleCommand = GuardedCommand<Absence>((row, ct) => SaveSingleAsync(row!, ct));
        DeleteCommand = GuardedCommand<long>((id, ct) => DeleteAsync(id, ct));
    }

    public ICommand RefreshCommand { get; }

    public ICommand OpenImportCommand { get; }

    public ICommand SaveSingleCommand { get; }

    public ICommand DeleteCommand { get; }

    public bool CanOpenImportCenter => _pilotSession is { IsPilotMode: true }
        ? PilotImportAccess.AllowsImport(_pilotSession.Bootstrap)
        : _availability?.IsPageAvailable("settings-imports") != false;

    /// <summary>H2: the page was permanently empty; it now seeds the active year and loads.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                SchoolYear = year;
            }
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            StatusMessage = "السنة الدراسية غير محددة";
            return;
        }

        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set => SetProperty(ref _schoolYear, value);
    }

    public IReadOnlyList<AbsenceDto> Rows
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

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        Rows = await _service.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);
    }

    public async Task SaveSingleAsync(Absence row, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        row.SchoolYear = SchoolYear;
        var result = await _service.SaveOneAsync(row, ct).ConfigureAwait(true);
        StatusMessage = result.Count > 0 ? "تم الحفظ" : "تم التجاوز (سلك مختلف)";
        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        await _service.DeleteByIdAsync(id, ct).ConfigureAwait(true);
        await RefreshAsync(ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Expands a medical-certificate range (inclusive bounds) into per-day
    /// justified full-day rows in <see cref="AbsenceDay"/> (Phase C4).
    /// </summary>
    public IReadOnlyList<AbsenceDay> ExpandCertificate(
        string studentCode, DateOnly start, DateOnly end, ISet<DateOnly>? holidays = null)
    {
        var merged = AbsenceRanges.MergeOverlaps([(start, end)]);
        var rows = new List<AbsenceDay>();
        foreach (var (s, e) in merged)
        {
            foreach (var day in AbsenceRanges.Expand(s, e, holidays))
            {
                rows.Add(new AbsenceDay
                {
                    StudentCode = studentCode,
                    AbsenceDate = day.Date,
                    IsFullDay = true,
                    Slots = string.Empty,
                    Hours = 0,
                    AbsenceType = AbsenceType.Justified,
                    Reason = "شهادة طبية",
                    Source = "certificate",
                    SchoolYear = SchoolYear,
                });
            }
        }

        return rows;
    }

    public async Task<BulkAbsenceResultDto> ReplaceByYearAsync(
        IEnumerable<Absence> rows, bool confirm, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        var result = await _service.ReplaceByYearAsync(SchoolYear, rows, confirm, ct)
            .ConfigureAwait(true);
        if (result.Success)
        {
            StatusMessage = $"تم الاستبدال: {result.Count} (حذف {result.Deleted})";
            await RefreshAsync(ct).ConfigureAwait(true);
        }

        return result;
    }
}
