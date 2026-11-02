namespace Pencil2.UI;

/// <summary>
/// Default Arabic texts for the built-in component labels. One place, so they can move to
/// resx in a single step once decision L2 (Arabic only vs ar/fr) is made.
/// </summary>
public static class UiText
{
    public const string Busy = "جارٍ التحميل…";
    public const string Retry = "إعادة المحاولة";
    public const string Close = "إغلاق";
    public const string Previous = "السابق";
    public const string Next = "التالي";
    public const string NoResults = "لا توجد نتائج";
    public const string ClearSearch = "مسح البحث";
    public const string Cancel = "إلغاء";
    public const string Confirm = "تأكيد";
    public const string ThemeTooltip = "تبديل المظهر الفاتح والداكن";

    /// <summary>Format: first item, last item, total (e.g. "عرض 1–20 من 340").</summary>
    public const string PagerRangeFormat = "عرض {0}–{1} من {2}";
}
