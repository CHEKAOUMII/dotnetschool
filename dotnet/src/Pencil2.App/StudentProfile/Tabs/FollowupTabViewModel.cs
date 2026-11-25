using System.Collections.ObjectModel;
using Pencil2.App.Common.Mvvm;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class FollowupTabViewModel : ProfileTabViewModel
{
    public FollowupTabViewModel(ICommandErrorSink? errorSink = null) : base("followup", errorSink, "actions_taken") { }

    public string? GuardianName
    {
        get => Text("guardian_name");
        set => SetText("guardian_name", value, nameof(GuardianName));
    }

    public string? GuardianPhone
    {
        get => Text("guardian_phone");
        set => SetText("guardian_phone", value, nameof(GuardianPhone));
    }

    public string? InterviewNotes
    {
        get => Text("interview_notes");
        set => SetText("interview_notes", value, nameof(InterviewNotes));
    }

    public string? PlanNotes
    {
        get => Text("plan_notes");
        set => SetText("plan_notes", value, nameof(PlanNotes));
    }

    public double? CallsCount
    {
        get => Number("calls_count");
        set => SetNumber("calls_count", value, nameof(CallsCount));
    }

    public double? MeetingsCount
    {
        get => Number("meetings_count");
        set => SetNumber("meetings_count", value, nameof(MeetingsCount));
    }

    public string? LastContact
    {
        get => Text("last_contact");
        set => SetDate("last_contact", value, nameof(LastContact));
    }

    public string? NextDate
    {
        get => Text("next_date");
        set => SetDate("next_date", value, nameof(NextDate));
    }

    public ObservableCollection<OptionToggle> ActionsTaken => Options("actions_taken");

}
