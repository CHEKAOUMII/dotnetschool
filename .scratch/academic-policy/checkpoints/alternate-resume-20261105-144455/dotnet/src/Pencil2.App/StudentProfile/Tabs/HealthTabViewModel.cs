using System.Collections.ObjectModel;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class HealthTabViewModel : ProfileTabViewModel
{
    public HealthTabViewModel() : base("health", "learning_disorders", "substances", "psych_symptoms") { }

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

}
