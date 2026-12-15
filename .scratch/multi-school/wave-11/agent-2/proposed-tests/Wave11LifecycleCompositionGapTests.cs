// Wave-11 track-2 DRAFT tests — NOT RUN, NOT COMPILED by the author.
// Placement when merged (after wave 10 settles):
//   dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave11LifecycleCompositionGapTests.cs
// Purpose: pin the fail-closed composition contract of
// AddLiveInvitationActivationPort (gap G-11-2-04, patch 0002 in this folder):
// without a composed ITenantCredentialResolver, resolving/previewing through
// IInvitationActivationPort must fail with the documented unavailable marker
// (HTTP 503 at the endpoint), never with a DI InvalidOperationException that
// surfaces as HTTP 500. These are pure DI tests: no PostgreSQL lab needed
// (the registry data source is constructed but never opened on this path).
// The merge owner must compile+run them on a fresh build before counting
// them, and add the class name to CI required-test lists if adopted.

using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed class Wave11LifecycleCompositionGapTests
{
    // Never opened: NpgsqlDataSource.Create only parses the string. No secret.
    private const string DummyActivationConnection =
        "Host=127.0.0.1;Port=1;Database=pencil2_wave11_dummy;Username=wave11_dummy;Password=dummy-not-a-secret";

    private sealed class FakeCredentialResolver : ITenantCredentialResolver
    {
        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct) =>
            Task.FromResult("Host=127.0.0.1;Database=should-never-be-opened-by-this-test");
    }

    [Fact]
    public async Task MissingCredentialResolverYieldsUnavailablePortNotDiFailure()
    {
        var services = new ServiceCollection();
        services.AddLiveInvitationActivationPort(DummyActivationConnection);
        using ServiceProvider provider = services.BuildServiceProvider();

        IInvitationActivationPort port = provider.GetRequiredService<IInvitationActivationPort>();

        InvitationActivationUnavailableException ex = await Assert.ThrowsAsync<InvitationActivationUnavailableException>(
            () => port.PreviewAsync("DEMO-A", "synthetic-token", CancellationToken.None));
        Assert.Equal(
            "Invitation activation is not composed (no tenant credential resolver).",
            ex.Message);
    }

    [Fact]
    public async Task MissingCredentialResolverDestinationResolvesNowhere()
    {
        var services = new ServiceCollection();
        services.AddLiveInvitationActivationPort(DummyActivationConnection);
        using ServiceProvider provider = services.BuildServiceProvider();

        IInvitationTenantDestinationResolver resolver =
            provider.GetRequiredService<IInvitationTenantDestinationResolver>();

        InvitationTenantDestination? destination =
            await resolver.ResolveAsync("DEMO-A", CancellationToken.None);

        Assert.Null(destination);
    }

    [Fact]
    public void WithCredentialResolverPortResolvesToLiveAdapter()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantCredentialResolver>(new FakeCredentialResolver());
        services.AddLiveInvitationActivationPort(DummyActivationConnection);
        using ServiceProvider provider = services.BuildServiceProvider();

        IInvitationActivationPort port = provider.GetRequiredService<IInvitationActivationPort>();

        // Type-level assertion only: calling Preview would open the dummy
        // registry connection, which this pure test deliberately avoids.
        Assert.IsAssignableFrom<InvitationActivationPortAdapter>(port);
        Assert.IsType<InvitationActivationPortAdapter>(port);
    }
}
