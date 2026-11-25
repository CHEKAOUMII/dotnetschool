using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace Pencil2.App.Tests.Settings;

/// <summary>M17: the new-user password must be a PasswordBox, not a TextBox.</summary>
public sealed class UsersAdminViewXamlTests
{
    private static string XamlPath([CallerFilePath] string source = "")
    {
        string testsSettings = Path.GetDirectoryName(source)!;
        return Path.GetFullPath(Path.Combine(
            testsSettings, "..", "..", "..", "src", "Pencil2.App", "Settings", "Views", "UsersAdminView.xaml"));
    }

    [Fact]
    public void PasswordFieldIsAPasswordBox()
    {
        string xaml = File.ReadAllText(XamlPath());

        Assert.Contains("<PasswordBox x:Name=\"NewPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding NewPassword", xaml, StringComparison.Ordinal);
    }
}
