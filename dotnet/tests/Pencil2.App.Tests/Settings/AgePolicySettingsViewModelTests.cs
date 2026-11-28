using Pencil2.App.Settings;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Settings;

public sealed class AgePolicySettingsViewModelTests
{
    [Fact]
    public async Task AuthorizedSavePersistsConfiguredPolicyAndResetRestoresDefaults()
    {
        InMemoryStore store = new();
        var actor = new Actor(new ActorContext(
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Admin }));
        SettingsMinService settings = new(store, actor);
        LevelAgePolicyService policies = new(settings, actor);
        AgePolicySettingsViewModel vm = new(policies, actor, new RecordingErrorSink());

        await vm.LoadAsync(CycleCodes.Collegial);
        vm.RiskGapYears = 1;
        vm.CriticalGapYears = 4;
        vm.CompulsoryCutoff = 18;
        vm.ExpectedAges[0].Age = 13;
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        Assert.Equal(1, (await policies.GetForCycleAsync(CycleCodes.Collegial)).RiskGapYears);
        Assert.Contains("59.21", vm.LegalExplanation);
        Assert.Contains("18", vm.LegalExplanation);

        vm.ExpectedAges[0].Age = 14;
        Assert.True(vm.IsDirty);
        await vm.ResetCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        Assert.Equal(2, (await policies.GetForCycleAsync(CycleCodes.Collegial)).RiskGapYears);
    }

    [Fact]
    public async Task ViewerCannotSave()
    {
        var actor = new Actor(new ActorContext(
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Teacher }));
        AgePolicySettingsViewModel vm = new(
            new LevelAgePolicyService(new SettingsMinService(new InMemoryStore(), actor), actor),
            actor,
            new RecordingErrorSink());

        await vm.LoadAsync(CycleCodes.Collegial);
        Assert.False(vm.CanWrite);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    private sealed class Actor(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class InMemoryStore : ISettingsStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(_values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            _values[key] = value;
            return Task.CompletedTask;
        }
    }
}
