using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Correspondence;

/// <summary>
/// Correspondence page model: letters in/out per year, save + mark-printed.
/// Letter direction/type vocabulary follows Attadbir feuil_irsal/warid
/// scenarios (outgoing dispatch vs incoming receipt); exact code mapping
/// is recorded in the parity checklist.
/// </summary>
public sealed class CorrespondenceViewModel : INotifyPropertyChanged
{
    private readonly CorrespondenceService _service;
    private readonly string _cycleCode;

    private string _schoolYear = string.Empty;
    private IReadOnlyList<CorrespondenceLetterDto> _letters = [];
    private string? _statusMessage;

    public CorrespondenceViewModel(CorrespondenceService service, string cycleCode)
    {
        _service = service;
        _cycleCode = cycleCode;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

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

    public void Refresh() => Letters = _service.ListByYear(SchoolYear, _cycleCode);

    public long Save(CorrespondenceLetter letter)
    {
        letter.SchoolYear = SchoolYear;
        long id = _service.Save(letter, _cycleCode);
        StatusMessage = "تم حفظ المراسلة";
        Refresh();
        return id;
    }

    public void MarkPrinted(long id)
    {
        _service.MarkPrinted(id, _cycleCode);
        Refresh();
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
