namespace Pencil2.Application.Teachers;

/// <summary>Client-side pager math (legacy `renderTeachersPagination`).</summary>
public static class TeacherListPaging
{
    public static int TotalPages(int count, int pageSize)
    {
        int size = Math.Max(1, pageSize);
        return Math.Max(1, (Math.Max(0, count) + size - 1) / size);
    }

    public static int ClampPage(int page, int totalPages) =>
        Math.Clamp(page, 1, Math.Max(1, totalPages));

    public static IReadOnlyList<T> Slice<T>(IReadOnlyList<T> source, int page, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(source);
        int size = Math.Max(1, pageSize);
        int start = (ClampPage(page, TotalPages(source.Count, size)) - 1) * size;
        return source.Skip(start).Take(size).ToList();
    }
}
