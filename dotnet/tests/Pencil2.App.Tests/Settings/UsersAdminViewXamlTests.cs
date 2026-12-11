using System.IO;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Settings;

/// <summary>M17: the new-user password must be a PasswordBox, not a TextBox.</summary>
public sealed class UsersAdminViewXamlTests
{
    [Fact]
    public void PasswordFieldIsAPasswordBox()
    {
        string xaml = File.ReadAllText(Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Settings", "Views", "UsersAdminView.xaml"));

        Assert.Contains("<PasswordBox x:Name=\"NewPasswordBox\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Text=\"{Binding NewPassword", xaml, StringComparison.Ordinal);
    }
}
