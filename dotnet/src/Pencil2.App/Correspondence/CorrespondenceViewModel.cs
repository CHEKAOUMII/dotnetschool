using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Correspondence;

/// <summary>
/// Correspondence page model: letters in/out per year, save + mark-printed.
/// Letter direction/type vocabulary follows Attadbir feuil_irsal/warid
/// scenarios (outgoing dispatch vs incoming receipt); exact code mapping
/// is recorded in the parity checklist. The cycle comes from the session actor.
/// </summary>
public sealed class CorrespondenceViewModel : INotifyPropertyChanged, IPageActivation
{
    private readonly CorrespondenceService _service;
    private readonly ISchoolYearProvider? _schoolYears;

    private string _schoolYear = string.Empty;
    private IReadOnlyList<CorrespondenceLetterDto> _letters = [];
    private string? _statusMessage;

    public CorrespondenceViewModel(
        CorrespondenceService service, ISchoolYearProvider? schoolYears = null)
    {
        _service = service;
        _schoolYears = schoolYears;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>H2: the page was permanently empty; it now seeds the active year and loads.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null && string.IsNullOrWhiteSpace(SchoolYear))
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
        set { _schoolYear = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<CorrespondenceLetterDto> Letters
    {
        get => _letters;
        private set { _letters = value; OnPropertyChanged(); }
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set { _statusMessage = value; OnPropertyChanged(); }
    }

    public async Task RefreshAsync(CancellationToken ct = default) =>
        Letters = await _service.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);

    public async Task<long> SaveAsync(CorrespondenceLetter letter, CancellationToken ct = default)
    {
        letter.SchoolYear = SchoolYear;
        long id = await _service.SaveAsync(letter, ct).ConfigureAwait(true);
        StatusMessage = "تم حفظ المراسلة";
        await RefreshAsync(ct).ConfigureAwait(true);
        return id;
    }

    public async Task MarkPrintedAsync(long id, CancellationToken ct = default)
    {
        await _service.MarkPrintedAsync(id, ct).ConfigureAwait(true);
        await RefreshAsync(ct).ConfigureAwait(true);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
