using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// WPF creates process-wide state (<see cref="System.Windows.Application"/>,
/// dispatchers and resource dictionaries). Keep UI-thread tests in one
/// non-parallel collection so they cannot race each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfUiCollectionDefinition
{
    public const string Name = "WPF UI";
}
