// Shared staff/students reconstruction (§4): paging math behind PagedDataGrid.
// Mirrors the legacy render*Pagination helpers (staff-attendance.js,
// compensation-tracking.js): an empty set still reports page 1 (PQ-4), the
// numbered window shows up to 5 pages with first/last shortcuts and ellipsis.
namespace Pencil2.Application.Staff;

/// <summary>1-based item range for the current page; (0, 0) when empty.</summary>
public sealed record PageRange(int Start, int End, int Total);

public static class Pagination
{
    /// <summary>
    /// Page count for <paramref name="total"/> items. An empty set reports 1
    /// page (legacy PQ-4: pager never shows "page 0").
    /// </summary>
    public static int TotalPages(int total, int pageSize)
    {
        if (pageSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, "Page size must be >= 1.");
        }

        if (total <= 0)
        {
            return 1;
        }

        return ((total - 1) / pageSize) + 1;
    }

    /// <summary>Clamps a 1-based page into 1..<paramref name="totalPages"/>.</summary>
    public static int ClampPage(int page, int totalPages)
    {
        if (totalPages < 1)
        {
            return 1;
        }

        return Math.Min(Math.Max(page, 1), totalPages);
    }

    /// <summary>1-based item range shown on <paramref name="page"/>.</summary>
    public static PageRange ItemRange(int page, int pageSize, int total)
    {
        if (total <= 0)
        {
            return new PageRange(0, 0, 0);
        }

        int clamped = ClampPage(page, TotalPages(total, pageSize));
        int start = ((clamped - 1) * pageSize) + 1;
        return new PageRange(start, Math.Min(clamped * pageSize, total), total);
    }

    /// <summary>
    /// Numbered pager window (legacy-faithful): up to
    /// <paramref name="maxVisible"/> consecutive pages around the current page,
    /// plus first/last shortcuts. <c>null</c> entries mark ellipsis gaps.
    /// </summary>
    public static IReadOnlyList<int?> PageWindow(int page, int totalPages, int maxVisible = 5)
    {
        if (maxVisible < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxVisible), maxVisible, "Window must be >= 1.");
        }

        if (totalPages < 1)
        {
            return Array.Empty<int?>();
        }

        int current = ClampPage(page, totalPages);
        int startPage = Math.Max(1, current - (maxVisible / 2));
        int endPage = Math.Min(totalPages, (startPage + maxVisible) - 1);
        if ((endPage - startPage) < (maxVisible - 1))
        {
            startPage = Math.Max(1, (endPage - maxVisible) + 1);
        }

        List<int?> window = new();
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
