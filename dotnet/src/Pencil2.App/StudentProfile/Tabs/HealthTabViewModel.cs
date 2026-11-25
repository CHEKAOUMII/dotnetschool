using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Pencil2.App.Common.Mvvm;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class HealthTabViewModel : ProfileTabViewModel
{
    public HealthTabViewModel(ICommandErrorSink? errorSink = null) : base("health", errorSink, "learning_disorders", "substances", "psych_symptoms") { }

    public string? HealthGen
    {
        get => Text("health_gen");
        set => SetText("health_gen", value, nameof(HealthGen));
    }

    public string? Disability
    {
        get => Text("disability");
        set => SetText("disability", value, nameof(Disability));
    }

    public string? Sleep
    {
        get => Text("sleep");
        set => SetText("sleep", value, nameof(Sleep));
    }

    public string? Nutrition
    {
        get => Text("nutrition");
        set => SetText("nutrition", value, nameof(Nutrition));
    }

    public string? Chronic
    {
        get => Text("chronic");
        set => SetText("chronic", value, nameof(Chronic));
    }

    public string? Treatment
    {
        get => Text("treatment");
        set => SetText("treatment", value, nameof(Treatment));
    }

    public string? PsychSupport
    {
        get => Text("psych_support");
        set => SetText("psych_support", value, nameof(PsychSupport));
    }

    public string? PsychReferral
    {
        get => Text("psych_referral");
        set => SetText("psych_referral", value, nameof(PsychReferral));
    }

    public string? HealthNotes
    {
        get => Text("health_notes");
        set => SetText("health_notes", value, nameof(HealthNotes));
    }

    public string? PsychNotes
    {
        get => Text("psych_notes");
        set => SetText("psych_notes", value, nameof(PsychNotes));
    }

    public int? Mood
    {
        get => Scale("mood");
        set => SetScale("mood", value, nameof(Mood));
    }

    public int? Motivation
    {
        get => Scale("motivation");
        set => SetScale("motivation", value, nameof(Motivation));
    }

    public int? Confidence
    {
        get => Scale("confidence");
        set => SetScale("confidence", value, nameof(Confidence));
    }

    public ObservableCollection<OptionToggle> LearningDisorders => Options("learning_disorders");

    public ObservableCollection<OptionToggle> Substances => Options("substances");

    public ObservableCollection<OptionToggle> PsychSymptoms => Options("psych_symptoms");

    public string HealthSummary => Summarize(
        [("الحالة العامة", RecordedRadio("health_gen")), ("الإعاقة", RecordedRadio("disability")),
         ("النوم", RecordedRadio("sleep")), ("التغذية", RecordedRadio("nutrition")),
         ("يتلقى علاجاً", RecordedRadio("treatment"))],
        [SelectionSummary("learning_disorders", "صعوبات/احتياجات"), SelectionSummary("substances", "سلوكيات مؤثرة"),
         string.IsNullOrWhiteSpace(Chronic) ? null : "أمراض مزمنة: مسجلة",
         string.IsNullOrWhiteSpace(HealthNotes) ? null : "توجد ملاحظات صحية"],
        "لا توجد بيانات صحية مسجلة بعد");

    public string PsychSummary => Summarize(
        [("المزاج", ScaleLabel(Mood)), ("الدافعية", ScaleLabel(Motivation)),
         ("الثقة بالنفس", ScaleLabel(Confidence)), ("دعم نفسي حالي", RecordedRadio("psych_support")),
         ("الحاجة إلى إحالة", RecordedRadio("psych_referral"))],
        [SelectionSummary("psych_symptoms", "أعراض ملحوظة"),
         string.IsNullOrWhiteSpace(PsychNotes) ? null : "توجد ملاحظات نفسية"],
        "لا توجد بيانات نفسية مسجلة بعد");

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName != nameof(RadioSelectionLabels))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(HealthSummary)));
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(PsychSummary)));
        }
    }

    private string? RecordedRadio(string key) =>
        string.IsNullOrEmpty(Text(key)) ? null : GetRadioSelectionLabel(key);

    private static string? ScaleLabel(int? scale) => scale is null ? null
        : scale is >= 1 and <= 5 ? ProfileFieldOptions.ScaleLabels[scale.Value - 1]
        : scale.Value.ToString(CultureInfo.InvariantCulture);

    private string? SelectionSummary(string key, string label)
    {
        IReadOnlyList<string> selected = SelectedValues(key);
        if (selected.Count == 0)
        {
            return null;
        }
        var labels = selected.Take(2).Select(selectedValue =>
            Options(key).FirstOrDefault(option => option.Option.Value == selectedValue)?.Option.LabelAr ?? selectedValue);
        return $"{label}: {string.Join("، ", labels)}{(selected.Count > 2 ? "، …" : string.Empty)}";
    }

    private static string Summarize(
        (string Label, string? Value)[] fields, string?[] extras, string emptySummary)
    {
        var recorded = fields.Where(field => field.Value is not null)
            .Select(field => $"{field.Label}: {field.Value}").Concat(extras.OfType<string>()).ToList();
        if (recorded.Count == 0)
        {
            return emptySummary;
        }
        string[] missing = fields.Where(field => field.Value is null).Select(field => field.Label).ToArray();
        if (missing.Length > 0)
        {
            recorded.Add($"لم تسجل: {string.Join("، ", missing)}");
        }
        return string.Join(" • ", recorded);
    }
}
