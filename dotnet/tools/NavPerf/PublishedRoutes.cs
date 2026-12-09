namespace NavPerf;

internal enum FirstUsefulSignal
{
    /// <summary>A data grid exposes at least one row.</summary>
    GridRows,

    /// <summary>An edit control is enabled and holds a non-empty value. The value itself is not stored.</summary>
    TextValue,
}

/// <summary>
/// One published-process destination. The light comparison route is school identity
/// (<c>settings-school</c>), the page the loading plan uses as a light control.
/// </summary>
internal sealed record PublishedRoute(
    string PageId,
    string? GroupName,
    string PageName,
    string SignalName,
    FirstUsefulSignal Signal,
    string? OpenRecordPrefix,
    string? TabProbeName,
    string? TabProbeGridName)
{
    public static IReadOnlyList<string> DefaultPageIds { get; } =
    [
        "settings-school",
        "students-list",
        "settings-defaults",
    ];

    public static PublishedRoute Require(string pageId) =>
        All.FirstOrDefault(route => string.Equals(route.PageId, pageId, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException(
            "published measurement has no UI signal for page '" + pageId
            + "'. Supported: " + string.Join(", ", All.Select(route => route.PageId)));

    public static readonly PublishedRoute[] All =
    [
        new(
            "settings-school",
            "الإعدادات والإدارة",
            "إعدادات المؤسسة",
            "اسم المؤسسة",
            FirstUsefulSignal.TextValue,
            null,
            null,
            null),
        new(
            "students-list",
            "تدبير التلاميذ",
            "لائحة التلاميذ",
            "جدول لوائح التلاميذ",
            FirstUsefulSignal.GridRows,
            "عرض ملف التلميذ",
            null,
            null),
        new(
            "settings-defaults",
            "الإعدادات والإدارة",
            "المعطيات المرجعية",
            "جدول معاملات المواد",
            FirstUsefulSignal.GridRows,
            null,
            "تبويب عدد الفروض",
            "جدول عدد الفروض"),
    ];
}
