using System.Collections.ObjectModel;
using Pencil2.App.Common.Mvvm;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class SocialTabViewModel : ProfileTabViewModel
{
    public SocialTabViewModel(ICommandErrorSink? errorSink = null) : base("social", errorSink, "social_risks") { }

    public string? FamilyStatus
    {
        get => Text("family_status");
        set => SetText("family_status", value, nameof(FamilyStatus));
    }

    public string? ParentsEdu
    {
        get => Text("parents_edu");
        set => SetText("parents_edu", value, nameof(ParentsEdu));
    }

    public string? Housing
    {
        get => Text("housing");
        set => SetText("housing", value, nameof(Housing));
    }

    public string? StudyPlace
    {
        get => Text("study_place");
        set => SetText("study_place", value, nameof(StudyPlace));
    }

    public string? TeachersRel
    {
        get => Text("teachers_rel");
        set => SetText("teachers_rel", value, nameof(TeachersRel));
    }

    public string? PeersRel
    {
        get => Text("peers_rel");
        set => SetText("peers_rel", value, nameof(PeersRel));
    }

    public string? Notes
    {
        get => Text("notes");
        set => SetText("notes", value, nameof(Notes));
    }

    public ObservableCollection<OptionToggle> SocialRisks => Options("social_risks");

}
