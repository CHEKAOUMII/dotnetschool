using Pencil2.Application.Staff;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class PagerMathParityTests
{
    [Theory]
    [InlineData(0, 10)]
    [InlineData(-5, 10)]
    [InlineData(1, 10)]
    [InlineData(9, 10)]
    [InlineData(10, 10)]
    [InlineData(11, 10)]
    [InlineData(19, 10)]
    [InlineData(20, 10)]
    [InlineData(21, 10)]
    [InlineData(100, 25)]
    [InlineData(101, 25)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(500, 15)]
    public void TotalPagesParityMatchesAcrossEdgeCases(int total, int pageSize)
    {
        int uiResult = PagerMath.TotalPages(total, pageSize);
        int appResult = Pagination.TotalPages(total, pageSize);

        Assert.Equal(appResult, uiResult);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void TotalPagesThrowsArgumentOutOfRangeExceptionWhenPageSizeIsZeroOrNegative(int invalidPageSize)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PagerMath.TotalPages(10, invalidPageSize));
        Assert.Throws<ArgumentOutOfRangeException>(() => Pagination.TotalPages(10, invalidPageSize));
    }

    [Theory]
    [InlineData(-10, 5)]
    [InlineData(0, 5)]
    [InlineData(1, 5)]
    [InlineData(2, 5)]
    [InlineData(3, 5)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    [InlineData(100, 5)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(-1, -1)]
    public void ClampPageParityMatchesAcrossEdgeCases(int page, int totalPages)
    {
        int uiClamped = PagerMath.ClampPage(page, totalPages);
        int appClamped = Pagination.ClampPage(page, totalPages);

        Assert.Equal(appClamped, uiClamped);
    }

    [Theory]
    [InlineData(1, 10, 0)]
    [InlineData(1, 10, -5)]
    [InlineData(0, 10, 0)]
    [InlineData(1, 10, 1)]
    [InlineData(2, 10, 1)]
    [InlineData(1, 10, 10)]
    [InlineData(2, 10, 20)]
    [InlineData(1, 10, 25)]
    [InlineData(2, 10, 25)]
    [InlineData(3, 10, 25)]
    [InlineData(-2, 10, 25)]
    [InlineData(0, 10, 25)]
    [InlineData(99, 10, 25)]
    [InlineData(1, 1, 3)]
    [InlineData(2, 1, 3)]
    [InlineData(3, 1, 3)]
    public void ItemRangeParityMatchesAcrossEdgeCases(int page, int pageSize, int total)
    {
        PagerMath.PageRange uiRange = PagerMath.ItemRange(page, pageSize, total);
        Pencil2.Application.Staff.PageRange appRange = Pagination.ItemRange(page, pageSize, total);

        Assert.Equal(appRange.Start, uiRange.Start);
        Assert.Equal(appRange.End, uiRange.End);
        Assert.Equal(appRange.Total, uiRange.Total);
    }

    [Theory]
    [InlineData(1, 0, 5)]
    [InlineData(1, -1, 5)]
    [InlineData(1, 1, 5)]
    [InlineData(1, 3, 5)]
    [InlineData(2, 3, 5)]
    [InlineData(3, 3, 5)]
    [InlineData(1, 5, 5)]
    [InlineData(3, 5, 5)]
    [InlineData(5, 5, 5)]
    [InlineData(1, 10, 5)]
    [InlineData(2, 10, 5)]
    [InlineData(3, 10, 5)]
    [InlineData(4, 10, 5)]
    [InlineData(5, 10, 5)]
    [InlineData(6, 10, 5)]
    [InlineData(7, 10, 5)]
    [InlineData(8, 10, 5)]
    [InlineData(9, 10, 5)]
    [InlineData(10, 10, 5)]
    [InlineData(-5, 10, 5)]
    [InlineData(0, 10, 5)]
    [InlineData(50, 10, 5)]
    [InlineData(4, 10, 3)]
    [InlineData(1, 10, 7)]
    [InlineData(5, 10, 7)]
    [InlineData(10, 10, 7)]
    public void PageWindowParityMatchesAcrossEdgeCases(int page, int totalPages, int maxVisible)
    {
        IReadOnlyList<int?> uiWindow = PagerMath.PageWindow(page, totalPages, maxVisible);
        IReadOnlyList<int?> appWindow = Pagination.PageWindow(page, totalPages, maxVisible);

        Assert.Equal(appWindow, uiWindow);
    }

    [Fact]
    public void DefaultMaxVisibleOverloadYieldsIdenticalWindowsAcrossWideRange()
    {
        for (int totalPages = 1; totalPages <= 15; totalPages++)
        {
            for (int page = 0; page <= totalPages + 2; page++)
            {
                IReadOnlyList<int?> uiWindow = PagerMath.PageWindow(page, totalPages);
                IReadOnlyList<int?> appWindow = Pagination.PageWindow(page, totalPages);

                Assert.Equal(appWindow, uiWindow);
            }
        }
    }
}
