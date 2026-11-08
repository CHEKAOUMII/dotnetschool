namespace Pencil2.App.Tests.Architecture;

public sealed partial class XamlDesignRulesTests
{
    private static readonly Dictionary<string, Allowance> Allowlist = new(StringComparer.Ordinal)
    {
        ["R7|src/Pencil2.App/Shell/ShellWindow.xaml"] = new(4, "D-UI-SHELL: shell-only styles"),
    };
}
