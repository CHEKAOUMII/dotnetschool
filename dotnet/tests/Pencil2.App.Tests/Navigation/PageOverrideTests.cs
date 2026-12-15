using Pencil2.App.Navigation;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

/// <summary>Server bootstrap may narrow the fixed page matrix for the current session.</summary>
public sealed class PageOverrideTests
{
    private sealed class FakeStore : IPageAccessStore
    {
        public Dictionary<string, IReadOnlyList<string>> Rows { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<string>?> GetPageRolesAsync(
            string pageId, CancellationToken ct = default) =>
            Task.FromResult(Rows.TryGetValue(pageId, out IReadOnlyList<string>? roles) ? roles : null);

        public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(Rows);
    }

    [Fact]
    public async Task ServerCanRestrictTheBuiltInMatrixUntilSignOut()
    {
        FakeStore store = new();
        store.Rows["Students-Register.html"] = ["specialiste"];
        store.Rows["students-status"] = [];
        PageRegistry registry = new(store);
        await registry.LoadOverridesAsync();

        Assert.True(registry.CanAccess("specialiste", "students-register"));
        Assert.False(registry.CanAccess("directeur", "students-register"));
        Assert.False(registry.CanAccess("directeur", "students-status"));
        Assert.True(registry.CanAccess("directeur", "students-list"));
        Assert.DoesNotContain("students-status", registry.GetAllowedPages("directeur"));

        registry.InvalidateOverrideCache();
        Assert.True(registry.CanAccess("directeur", "students-register"));
        Assert.True(registry.CanAccess("directeur", "students-status"));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("developer")]
    [InlineData("specialiste")]
    [InlineData("surveillant")]
    [InlineData("censeur")]
    public async Task NeitherLookupPathCanGrantAccountAdministration(string denied)
    {
        FakeStore store = new();
        store.Rows["settings-users"] = [denied, "directeur"];
        PageRegistry registry = new(store);
        Assert.False(await registry.CanAccessAsync(denied, "settings-users"));
        Assert.True(await registry.CanAccessAsync("directeur", "settings-users"));
        await registry.LoadOverridesAsync();
        Assert.False(registry.CanAccess(denied, "settings-users"));
        Assert.DoesNotContain("settings-users", registry.GetAllowedPages(denied));
        Assert.True(registry.CanAccess("directeur", "settings-users"));
    }
}
