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

    public const string DateRangeFrom = "من";
    public const string DateRangeTo = "إلى";
    public const string DateRangeStartName = "تاريخ البداية";
    public const string DateRangeEndName = "تاريخ النهاية";
    public const string DateRangeOpenCalendar = "فتح التقويم لاختيار الفترة";
    public const string DateRangePickStart = "اختر تاريخ البداية من التقويم";
    public const string DateRangePickEndFormat = "اختر تاريخ النهاية (البداية: {0})";
    public const string DateRangePickSingle = "اختر التاريخ من التقويم";
    public const string DateRangePresetToday = "اليوم";
    public const string DateRangePresetTwoDays = "يومان";
    public const string DateRangePresetThreeDays = "3 أيام";
    public const string DateRangePresetWeek = "أسبوع";

    /// <summary>Format: first item, last item, total (e.g. "عرض 1–20 من 340").</summary>
    public const string PagerRangeFormat = "عرض {0}–{1} من {2}";
}
