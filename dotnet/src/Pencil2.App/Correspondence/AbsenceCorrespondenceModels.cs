using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Correspondence;

public enum AbsenteeMetric
{
    Total,
    Unjustified,
    Justified,
}

public static class AbsenceCorrespondenceTypes
{
    public const string Convocation = "convocation";
    public const string Reminder = "rappel";

    public static string Label(string value) => value?.Trim().ToLowerInvariant() switch
    {
        Convocation => "استدعاء ولي الأمر",
        Reminder => "تنبيه بشأن الغياب",
        "outgoing" => "مراسلة صادرة",
        _ => string.IsNullOrWhiteSpace(value) ? "مراسلة" : value,
    };
}

public sealed record CorrespondenceOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class AbsenteeCandidateRow : ObservableObject
{
    private bool _isSelected;
    private readonly Action? _selectionChanged;

    public AbsenteeCandidateRow(Action? selectionChanged = null)
    {
        _selectionChanged = selectionChanged;
    }

    public int OrderNumber { get; set; }
    public long? StudentId { get; init; }
    public required string StudentCode { get; init; }
    public required string FullName { get; init; }
    public string? FamilyName { get; init; }
    public string? Section { get; init; }
    public double TotalHours { get; init; }
    public double JustifiedHours { get; init; }
    public double UnjustifiedHours { get; init; }
    public double MatchingHours { get; init; }
    public DateOnly? LastLetterDate { get; init; }
    public string? LastLetterType { get; init; }
    public string LastLetterText => LastLetterDate is { } date
        ? $"{AbsenceCorrespondenceTypes.Label(LastLetterType ?? string.Empty)} — {date:dd/MM/yyyy}"
        : "لا توجد مراسلة";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _selectionChanged?.Invoke();
            }
        }
    }

    public void SetSelectedSilently(bool selected)
    {
        if (_isSelected == selected)
        {
            return;
        }

        _isSelected = selected;
        OnPropertyChanged(nameof(IsSelected));
    }
}

public sealed record AbsenceCorrespondenceLetterData(
    long? StudentId,
    string StudentCode,
    string FullName,
    string? FamilyName,
    string? Section,
    double TotalHours,
    double JustifiedHours,
    double UnjustifiedHours,
    DateOnly LetterDate,
    string LetterType,
    double MinimumHours,
    string SchoolYear);

public sealed record AbsenceCorrespondenceDocumentData(
    string SchoolYear,
    string CycleLabel,
    string Context,
    DateTimeOffset CapturedAt,
    IReadOnlyList<AbsenceCorrespondenceLetterData> Letters,
    DocumentBrandingSnapshot? Branding = null,
    bool ShowSeal = false);
