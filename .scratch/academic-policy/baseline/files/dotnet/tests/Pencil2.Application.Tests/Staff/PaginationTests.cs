using Pencil2.Application.Staff;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

public sealed class PaginationTests
{
    [Theory]
    [InlineData(0, 20, 1)]
    [InlineData(1, 20, 1)]
    [InlineData(20, 20, 1)]
    [InlineData(21, 20, 2)]
    [InlineData(868, 25, 35)]
    public void TotalPagesRoundsUpWithEmptySetOnPageOne(int total, int pageSize, int expected)
    {
        Assert.Equal(expected, Pagination.TotalPages(total, pageSize));
    }

    [Fact]
    public void TotalPagesRejectsInvalidPageSize()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Pagination.TotalPages(10, 0));
    }

    [Theory]
    [InlineData(0, 5, 1)]
    [InlineData(3, 5, 3)]
    [InlineData(9, 5, 5)]
    [InlineData(2, 0, 1)]
    public void ClampPageKeepsInRange(int page, int totalPages, int expected)
    {
        Assert.Equal(expected, Pagination.ClampPage(page, totalPages));
    }

    [Fact]
    public void ItemRangeReportsOneBasedWindow()
    {
        Assert.Equal(new PageRange(1, 20, 868), Pagination.ItemRange(1, 20, 868));
        Assert.Equal(new PageRange(21, 40, 868), Pagination.ItemRange(2, 20, 868));
        Assert.Equal(new PageRange(861, 868, 868), Pagination.ItemRange(44, 20, 868));
        Assert.Equal(new PageRange(861, 868, 868), Pagination.ItemRange(99, 20, 868));
        Assert.Equal(new PageRange(0, 0, 0), Pagination.ItemRange(1, 20, 0));
    }

    [Fact]
    public void PageWindowShowsFullRangeWhenSmall()
    {
        Assert.Equal(new int?[] { 1, 2, 3 }, Pagination.PageWindow(2, 3));
    }

    [Fact]
    public void PageWindowCentersWithEllipsis()
    {
        Assert.Equal(
            new int?[] { 1, null, 5, 6, 7, 8, 9, null, 20 },
            Pagination.PageWindow(7, 20));
    }

    [Fact]
    public void PageWindowPinsToStartAndEnd()
    {
        Assert.Equal(
            new int?[] { 1, 2, 3, 4, 5, null, 20 },
            Pagination.PageWindow(1, 20));
        Assert.Equal(
            new int?[] { 1, null, 16, 17, 18, 19, 20 },
            Pagination.PageWindow(20, 20));
    }
}
