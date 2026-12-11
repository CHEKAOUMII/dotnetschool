using System.Windows;
using Pencil2.App.Grades.Views;
using Pencil2.App.Navigation;

namespace Pencil2.App.Grades;

/// <summary>
/// Pilot bounds for grade sheets. Writes, class results, and calculation issuance stay off.
/// Local SQLCipher screens keep their own view-models; the parent wires this page only when
/// <c>ServerPilot:Enabled</c> is true.
/// </summary>
public static class PilotGradeSheetCapabilities
{
    public const string OverviewPageId = "grades-sheets";

    public const bool WritesSupported = false;

    public const bool ResultsSupported = false;

    public const bool IssuanceSupported = false;
}

/// <summary>
/// Registers the read-only grade sheet's navigation factory and view template.
/// </summary>
public static class GradeSheetOverviewPage
{
    public static void RegisterNavigation(INavigationService navigation, Func<GradeSheetOverviewViewModel> factory)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(factory);
        navigation.RegisterFactory(PilotGradeSheetCapabilities.OverviewPageId, () => factory());
    }

    public static void RegisterTemplate(ResourceDictionary resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        DataTemplateKey key = new(typeof(GradeSheetOverviewViewModel));
        if (resources.Contains(key))
        {
            return;
        }

        DataTemplate template = new() { DataType = typeof(GradeSheetOverviewViewModel) };
        template.VisualTree = new FrameworkElementFactory(typeof(GradeSheetOverviewView));
        resources.Add(key, template);
    }
}
