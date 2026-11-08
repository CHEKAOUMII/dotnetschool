using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Domain.Tests.Grading;

public sealed class ArabicTextTests
{
    [Fact]
    public void NormalizeStripsDiacriticsAndAlefs()
    {
        Assert.Equal("احمد", ArabicText.Normalize("  أَحْمَد  "));
    }

    [Fact]
    public void NormalizeHandlesNullAndMapsTehMarbuta()
    {
        Assert.Equal(string.Empty, ArabicText.Normalize(null));
        Assert.Equal("المدرسه", ArabicText.NormalizeKey("  المدرسة "));
    }
}
