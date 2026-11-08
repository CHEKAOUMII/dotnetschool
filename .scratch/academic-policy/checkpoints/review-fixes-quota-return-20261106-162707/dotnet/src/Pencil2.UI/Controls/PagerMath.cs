namespace Pencil2.UI.Controls;

/// <summary>
/// Paging math for <see cref="PagerControl"/>. Mirrors Pencil2.Application.Staff.Pagination
/// (an empty set still reports page 1; numbered window of up to 5 pages with first/last
/// shortcuts and ellipsis gaps) so Pencil2.UI stays free of domain references.
/// </summary>
internal static class PagerMath
{
    internal sealed record PageRange(int Start, int End, int Total);

    internal static int TotalPages(int total, int pageSize)
    {
        if (pageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "Page size must be >= 1.");
        }

        return total <= 0 ? 1 : ((total - 1) / pageSize) + 1;
    }

    internal static int ClampPage(int page, int totalPages) =>
        totalPages < 1 ? 1 : Math.Min(Math.Max(page, 1), totalPages);

    internal static PageRange ItemRange(int page, int pageSize, int total)
    {
        if (total <= 0)
        {
            return new PageRange(0, 0, 0);
        }

        int clamped = ClampPage(page, TotalPages(total, pageSize));
        int start = ((clamped - 1) * pageSize) + 1;
        return new PageRange(start, Math.Min(clamped * pageSize, total), total);
    }

    /// <summary>Consecutive pages around the current one plus first/last; null entries are ellipsis gaps.</summary>
    internal static IReadOnlyList<int?> PageWindow(int page, int totalPages, int maxVisible = 5)
    {
        if (totalPages < 1)
        {
            return [];
        }

        int current = ClampPage(page, totalPages);
        int startPage = Math.Max(1, current - (maxVisible / 2));
        int endPage = Math.Min(totalPages, (startPage + maxVisible) - 1);
        if ((endPage - startPage) < (maxVisible - 1))
        {
            startPage = Math.Max(1, (endPage - maxVisible) + 1);
        }

        List<int?> window = [];
        if (startPage > 1)
        {
            window.Add(1);
            if (startPage > 2)
            {
                window.Add(null);
            }
        }

        for (int i = startPage; i <= endPage; i++)
        {
            window.Add(i);
        }

        if (endPage < totalPages)
        {
            if (endPage < (totalPages - 1))
            {
                window.Add(null);
            }

            window.Add(totalPages);
        }

        return window;
    }
}
