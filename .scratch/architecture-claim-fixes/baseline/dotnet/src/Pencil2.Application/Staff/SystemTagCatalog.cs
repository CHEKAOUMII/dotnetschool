// Shared staff/students reconstruction (§5.6 / rebuild plan §6.5b): the legacy tag
// catalog, contextual detail config and the "time::HH:MM|title" details encoding.
// Source of truth: gestionScholaire3\js\data\system-tag-types.js (18 keys) and
// js/pages/staff-daily-report.js TAG_DETAIL_CONFIG. Labels are stored verbatim in
// system_tags.tag_label; keys are the stable DB identity used by the performance page
// (tag_key == 'inspection' → inspection, any other key → activity).
namespace Pencil2.Application.Staff;

/// <summary>One legacy system tag type (key / Arabic label / emoji prefix).</summary>
public sealed record SystemTagType(string Key, string Label, string Icon);

/// <summary>Contextual detail field for a tag type (legacy TAG_DETAIL_CONFIG).</summary>
public sealed record TagDetailConfig(string Label, string Placeholder);

public static class SystemTagTypes
{
    /// <summary>The 18 legacy tag keys, in the legacy order.</summary>
    public static IReadOnlyList<SystemTagType> All { get; } =
    [
        new("educational_activity", "نشاط تربوي", "🎓"),
        new("meeting", "اجتماع", "📋"),
        new("competition", "مسابقة", "🏆"),
        new("training", "تكوين / ورشة", "📝"),
        new("inspection", "زيارة تفتيشية", "🔍"),
        new("field_trip", "خرجة دراسية", "📍"),
        new("early_release", "خروج مبكر", "⏰"),
        new("short_session", "حصة ناقصة", "📉"),
        new("cancelled_session", "إلغاء حصة", "🚫"),
        new("cultural_activity", "نشاط ثقافي", "🎭"),
        new("sports_activity", "نشاط رياضي", "🏃"),
        new("disciplinary_council", "مجلس انضباطي", "⚖️"),
        new("school_incident", "حادثة مدرسية", "🚨"),
        new("holiday", "عطلة / توقف", "🏖️"),
        new("strike", "إضراب", "✊"),
        new("exam", "امتحان", "📝"),
        new("official_visit", "زيارة رسمية", "🏛️"),
        new("other", "أخرى", "📌"),
    ];

    private static readonly Dictionary<string, SystemTagType> ByKey =
        All.ToDictionary(type => type.Key, StringComparer.Ordinal);

    private static readonly Dictionary<string, TagDetailConfig> Details = new(StringComparer.Ordinal)
    {
        ["educational_activity"] = new("عنوان النشاط", "مثال: نشاط بيئي حول إعادة التدوير..."),
        ["cultural_activity"] = new("عنوان النشاط", "مثال: مسابقة في القراءة..."),
        ["sports_activity"] = new("عنوان النشاط", "مثال: دوري كرة القدم..."),
        ["inspection"] = new("اسم المفتش", "اسم المفتش التربوي..."),
        ["meeting"] = new("موضوع الاجتماع", "مثال: مجلس القسم..."),
        ["competition"] = new("اسم المسابقة", "مثال: الأولمبياد الجهوية للرياضيات..."),
        ["training"] = new("موضوع التكوين", "مثال: ورشة الرقمنة..."),
        ["field_trip"] = new("وجهة الخرجة", "مثال: زيارة متحف..."),
        ["disciplinary_council"] = new("موضوع المجلس", "مثال: اسم التلميذ..."),
        ["school_incident"] = new("وصف الحادثة", "مثال: سقوط تلميذ في الساحة..."),
        ["holiday"] = new("تفاصيل", "مثال: عطلة الربيع..."),
        ["strike"] = new("تفاصيل", "مثال: إضراب وطني..."),
        ["exam"] = new("اسم الامتحان", "مثال: الامتحان الموحد المحلي..."),
        ["official_visit"] = new("تفاصيل الزيارة", "مثال: زيارة المدير الإقليمي..."),
        ["early_release"] = new("السبب", "سبب الخروج المبكر..."),
        ["short_session"] = new("تفاصيل", "تفاصيل إضافية..."),
        ["cancelled_session"] = new("السبب", "سبب الإلغاء..."),
        ["other"] = new("تفاصيل", "تفاصيل إضافية..."),
    };

    public static SystemTagType? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out SystemTagType? type) ? type : null;

    /// <summary>Arabic label for a key, or the key itself when unknown (legacy fallback).</summary>
    public static string Label(string? key) =>
        Find(key)?.Label ?? (key ?? string.Empty);

    public static TagDetailConfig Detail(string? key) =>
        key is not null && Details.TryGetValue(key, out TagDetailConfig? config)
            ? config
            : new TagDetailConfig("تفاصيل", "تفاصيل إضافية...");
}

/// <summary>Autocomplete caps from the legacy mention dropdown (staff-daily-report.js).</summary>
public static class MentionLimits
{
    public const int Teachers = 8;
    public const int Inspectors = 4;
    public const int Subjects = 4;
    public const int Students = 6;

    /// <summary>Legacy saves every section.</summary>
    public const int Sections = int.MaxValue;
}

/// <summary>
/// "time::HH:MM|title" details encoding kept for Electron import compatibility.
/// No time ⇒ the details column carries the title only; no title and no time ⇒ null.
/// </summary>
public static class TagDetails
{
    public const string TimePrefix = "time::";

    public static string? Format(string? eventTime, string? title)
    {
        string? time = string.IsNullOrWhiteSpace(eventTime) ? null : eventTime.Trim();
        string text = title?.Trim() ?? string.Empty;
        if (time is not null)
        {
            return string.Concat(TimePrefix, time, "|", text);
        }

        return text.Length == 0 ? null : text;
    }

    public static (string? EventTime, string? Title) Parse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return (null, null);
        }

        string value = details.Trim();
        if (!value.StartsWith(TimePrefix, StringComparison.Ordinal))
        {
            return (null, value);
        }

        string payload = value[TimePrefix.Length..];
        int separator = payload.IndexOf('|');
        if (separator < 0)
        {
            return (payload.Length == 0 ? null : payload, null);
        }

        string time = payload[..separator].Trim();
        string title = payload[(separator + 1)..].Trim();
        return (time.Length == 0 ? null : time, title.Length == 0 ? null : title);
    }
}
