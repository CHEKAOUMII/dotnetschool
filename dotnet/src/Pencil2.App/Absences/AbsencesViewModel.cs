using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

/// <summary>
/// Absence-students page model: CRUD list, medical-certificate range entry,
/// and bulk replace with the INCOMPLETE_COVERAGE confirm flow.
/// Framework-free (plain INPC) so the shell can bind it to any XAML view.
/// The cycle is resolved by the service from the session actor, never by the page.
/// </summary>
public sealed class AbsencesViewModel : INotifyPropertyChanged, IPageActivation
{
    private readonly AbsenceService _service;
    private readonly ISchoolYearProvider? _schoolYears;

    private string _schoolYear = string.Empty;
    private IReadOnlyList<AbsenceDto> _rows = [];
    private string? _statusMessage;

    public AbsencesViewModel(AbsenceService service, ISchoolYearProvider? schoolYears = null)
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

    public IReadOnlyList<AbsenceDto> Rows
    {
        get => _rows;
        private set { _rows = value; OnPropertyChanged(); }
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set { _statusMessage = value; OnPropertyChanged(); }
    }

    public async Task RefreshAsync(CancellationToken ct = default) =>
        Rows = await _service.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);

    public async Task SaveSingleAsync(Absence row, CancellationToken ct = default)
    {
        row.SchoolYear = SchoolYear;
        var result = await _service.SaveOneAsync(row, ct).ConfigureAwait(true);
        StatusMessage = result.Count > 0 ? "تم الحفظ" : "تم التجاوز (سلك مختلف)";
        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await _service.DeleteByIdAsync(id, ct).ConfigureAwait(true);
        await RefreshAsync(ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Expands a medical-certificate range (inclusive bounds) into per-day
    /// justified rows, grouped by month key for the month-scoped upsert.
    /// </summary>
    public IReadOnlyList<Absence> ExpandCertificate(
        string studentCode, DateOnly start, DateOnly end, ISet<DateOnly>? holidays = null)
    {
        var merged = AbsenceRanges.MergeOverlaps([(start, end)]);
        var rows = new List<Absence>();
        foreach (var (s, e) in merged)
        {
            foreach (var day in AbsenceRanges.Expand(s, e, holidays))
            {
                rows.Add(new Absence
                {
                    StudentCode = studentCode,
                    AbsenceDate = day.Date,
                    Month = day.Date.Month.ToString(CultureInfo.InvariantCulture),
                    AbsenceType = AbsenceType.Justified,
                    Reason = "شهادة طبية",
                    SchoolYear = SchoolYear,
                });
            }
        }

        return rows;
    }

    public async Task<BulkAbsenceResultDto> ReplaceByYearAsync(
        IEnumerable<Absence> rows, bool confirm, CancellationToken ct = default)
    {
        var result = await _service.ReplaceByYearAsync(SchoolYear, rows, confirm, ct)
            .ConfigureAwait(true);
        if (result.Success)
        {
            StatusMessage = $"تم الاستبدال: {result.Count} (حذف {result.Deleted})";
            await RefreshAsync(ct).ConfigureAwait(true);
        }

        return result;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
