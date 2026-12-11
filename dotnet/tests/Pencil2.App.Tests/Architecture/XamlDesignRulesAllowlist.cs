namespace Pencil2.App.Tests.Architecture;

public sealed partial class XamlDesignRulesTests
{
    private static readonly Dictionary<string, Allowance> Allowlist = new(StringComparer.Ordinal)
    {
        ["R3|src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml"] =
            new(3, "D-UI-PROTOTYPE: local font sizes in the shared-student prototype."),
        ["R6|src/Pencil2.App/ImportCenter/Views/PilotMassarRosterPreviewView.xaml"] =
            new(3, "D-UI-IMPORT: existing density adjustments in the Massar roster preview."),
        ["R6|src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml"] =
            new(7, "D-UI-PROTOTYPE: local spacing in the shared-student prototype."),
        ["R9|src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml"] =
            new(1, "D-UI-PROTOTYPE: standalone shared-student prototype window."),
        ["R7|src/Pencil2.App/Shell/ShellWindow.xaml"] = new(4, "D-UI-SHELL: shell-only styles"),
    };
}
