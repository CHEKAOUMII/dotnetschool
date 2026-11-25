using Pencil2.App.Navigation;
using Xunit;

namespace Pencil2.App.Tests.Navigation;

/// <summary>M: cycle injection is keyed by [CycleCode], not just the parameter name.</summary>
public sealed class PageViewModelFactoryTests
{
    private sealed class RenamedCycleViewModel
    {
        public RenamedCycleViewModel([CycleCode] string cycle) => Cycle = cycle;

        public string Cycle { get; }
    }

    private sealed class PlainStringViewModel
    {
        public PlainStringViewModel(string value) => Value = value;

        public string Value { get; }
    }

    [Fact]
    public void AttributeMarksTheCycleParameterEvenAfterARename()
    {
        Assert.True(PageViewModelFactory.RequiresCycleCode(typeof(RenamedCycleViewModel)));
        Assert.False(PageViewModelFactory.RequiresCycleCode(typeof(PlainStringViewModel)));
    }
}
