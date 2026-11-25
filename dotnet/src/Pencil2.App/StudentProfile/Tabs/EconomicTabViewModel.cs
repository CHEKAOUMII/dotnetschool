using System.Collections.ObjectModel;
using Pencil2.App.Common.Mvvm;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class EconomicTabViewModel : ProfileTabViewModel
{
    public EconomicTabViewModel(ICommandErrorSink? errorSink = null) : base("economic", errorSink, "support_programs", "unmet_needs") { }

    public string? EcoStatus
    {
        get => Text("eco_status");
        set => SetText("eco_status", value, nameof(EcoStatus));
    }

    public string? IncomeSource
    {
        get => Text("income_source");
        set => SetText("income_source", value, nameof(IncomeSource));
    }

    public string? Transport
    {
        get => Text("transport");
        set => SetText("transport", value, nameof(Transport));
    }

    public string? Notes
    {
        get => Text("notes");
        set => SetText("notes", value, nameof(Notes));
    }

    public double? FamilySize
    {
        get => Number("family_size");
        set => SetNumber("family_size", value, nameof(FamilySize));
    }

    public double? SchoolingChildren
    {
        get => Number("schooling_children");
        set => SetNumber("schooling_children", value, nameof(SchoolingChildren));
    }

    public double? DistanceKm
    {
        get => Number("distance_km");
        set => SetNumber("distance_km", value, nameof(DistanceKm));
    }

    public ObservableCollection<OptionToggle> SupportPrograms => Options("support_programs");

    public ObservableCollection<OptionToggle> UnmetNeeds => Options("unmet_needs");

}
