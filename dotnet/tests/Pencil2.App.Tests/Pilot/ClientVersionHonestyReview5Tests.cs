// Review #5 (2026-12-15): the desktop client must declare its honest
// assembly version in X-App-Version in both routing modes. Tenant routing
// previously substituted the synthetic pair version (0.3.0) for the actual
// build version (0.2.0), so a build could pass a server floor it did not
// meet. Routing still switches the school-code behaviour only.
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class ClientVersionHonestyReview5Tests
{
    [Fact]
    public void TenantRoutingStillDeclaresTheAssemblyVersion()
    {
        var options = new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true };

        Assert.Equal(ServerPilotOptions.ResolveClientAppVersion(), options.EffectiveClientAppVersion);
    }

    [Fact]
    public void SingleSchoolModeDeclaresTheSameAssemblyVersion()
    {
        var single = new ServerPilotOptions(Enabled: true);
        var routing = new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true };

        Assert.Equal(ServerPilotOptions.ResolveClientAppVersion(), single.EffectiveClientAppVersion);
        Assert.Equal(single.EffectiveClientAppVersion, routing.EffectiveClientAppVersion);
    }
}
