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
/// </summary>
public sealed class AbsencesViewModel : INotifyPropertyChanged, IPageActivation
{
    private readonly AbsenceService _service;
    private readonly string _cycleCode;
    private readonly ISchoolYearProvider? _schoolYears;

    private string _schoolYear = string.Empty;
    private IReadOnlyList<AbsenceDto> _rows = [];
    private string? _statusMessage;

    public AbsencesViewModel(AbsenceService service, [CycleCode] string cycleCode, ISchoolYearProvider? schoolYears = null)
    {
        _service = service;
        _cycleCode = cycleCode;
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

        await Task.Run(Refresh, ct).ConfigureAwait(true);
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

    public void Refresh() => Rows = _service.ListByYear(SchoolYear, _cycleCode);

    public void SaveSingle(Absence row)
    {
        row.SchoolYear = SchoolYear;
        var result = _service.SaveOne(row, _cycleCode);
        StatusMessage = result.Count > 0 ? "تم الحفظ" : "تم التجاوز (سلك مختلف)";
        Refresh();
    }

    public void Delete(long id)
    {
        _service.DeleteById(id, _cycleCode);
        Refresh();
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
                    CycleCode = _cycleCode,
                });
            }
        }

        return rows;
    }

    public BulkAbsenceResultDto ReplaceByYear(IEnumerable<Absence> rows, bool confirm)
    {
        var result = _service.ReplaceByYear(SchoolYear, rows, _cycleCode, confirm);
        if (result.Success)
        {
            StatusMessage = $"تم الاستبدال: {result.Count} (حذف {result.Deleted})";
            Refresh();
        }

        return result;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
