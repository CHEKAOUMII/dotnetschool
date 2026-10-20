using Pencil2.App.Navigation;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

/// <summary>H5/D5: imported page_role_access rows override the built-in matrix.</summary>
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
    public async Task OverridesReplaceTheBuiltInRolesForSyncAccessChecks()
    {
        FakeStore store = new();
        // students-register defaults to principal/supervisor/guardian/admin-assistant.
        store.Rows["students-register"] = ["teacher"];
        // students-status defaults to the same set; an empty override denies everyone.
        store.Rows["students-status"] = [];
        PageRegistry registry = new(store);

        await registry.LoadOverridesAsync();

        Assert.True(registry.CanAccess("teacher", "students-register"));
        Assert.False(registry.CanAccess("principal", "students-register"));
        Assert.False(registry.CanAccess("principal", "students-status"));
        Assert.True(registry.CanAccess("teacher", "students-list"), "pages without a row keep the matrix");
        Assert.Contains("students-register", registry.GetAllowedPages("teacher"));
        Assert.DoesNotContain("students-register", registry.GetAllowedPages("principal"));
        Assert.DoesNotContain("students-status", registry.GetAllowedPages("principal"));
    }

    [Fact]
    public async Task AdminAndDeveloperStillBypassOverrides()
    {
        FakeStore store = new();
        store.Rows["settings-users"] = [];
        PageRegistry registry = new(store);

        await registry.LoadOverridesAsync();

        Assert.True(registry.CanAccess("admin", "settings-users"));
        Assert.True(registry.CanAccess("developer", "settings-users"));
    }

    [Fact]
    public async Task OverridePageIdsAreNormalized()
    {
        FakeStore store = new();
        store.Rows["Students-Register.html"] = ["teacher"];
        PageRegistry registry = new(store);

        await registry.LoadOverridesAsync();

        Assert.True(registry.CanAccess("teacher", "students-register"));
    }

    [Fact]
    public async Task InvalidateDropsTheLoadedOverrides()
    {
        FakeStore store = new();
        store.Rows["students-register"] = ["teacher"];
        PageRegistry registry = new(store);
        await registry.LoadOverridesAsync();

        registry.InvalidateOverrideCache();

        Assert.False(registry.CanAccess("teacher", "students-register"));
    }
}
