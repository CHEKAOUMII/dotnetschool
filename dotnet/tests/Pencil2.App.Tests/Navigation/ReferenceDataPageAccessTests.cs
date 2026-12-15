// Task 7: the WPF page registry and the Application page matrix are duplicated
// tables; this pins that both grant settings-defaults to the same roles.
using Pencil2.App.Navigation;
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

public sealed class ReferenceDataPageAccessTests
{
    [Fact]
    public void SettingsDefaultsRolesAgreeBetweenRegistryAndPageAccess()
    {
        PageRegistry registry = new();
        PageDescriptor page = registry.Pages.Single(descriptor => descriptor.Id == "settings-defaults");
        IReadOnlyList<string> expected = PageAccess.GetEffectivePageRoles("settings-defaults");

        Assert.Equal(
            expected.OrderBy(role => role, StringComparer.Ordinal).ToList(),
            page.Roles.OrderBy(role => role, StringComparer.Ordinal).ToList());
        Assert.True(registry.CanAccess(Roles.Directeur, "settings-defaults"));
        Assert.False(registry.CanAccess(Roles.Specialiste, "settings-defaults"));
    }
}
