// Port of js/shared/errors/orientation-error-contract.js (M9).
// Locked shared codes must not be silently renamed. SYNC_ERROR is kept in the
// catalog for vocabulary parity but is never emitted (no sync implementation, F16).

namespace Pencil2.Domain.Profile;

public enum OrientationSeverity
{
    Info,
    Warning,
    Error
}

public sealed record OrientationErrorDefinition(
    string Code,
    string Message,
    OrientationSeverity Severity,
    bool Retryable,
    string Classification,
    string Section,
    bool ExpectsDetails);

public static class OrientationErrors
{
    public const int MaxSkipReasons = 40;
    public const int HardMaxSkipReasons = 80;
    public const string UnknownMessage = "حدث خطأ داخلي";
    public const string InternalErrorCode = "INTERNAL_ERROR";

    public static readonly IReadOnlyList<string> LockedSharedCodes =
    [
        "INVALID_SCHOOL_YEAR", "INVALID_RECORD", "DATABASE_ERROR", "IMPORT_ROLLBACK",
        "LIST_LOAD_ERROR", "STATS_LOAD_ERROR", "SYNC_ERROR", "SCHOOL_YEAR_MISMATCH"
    ];

    public static readonly IReadOnlyDictionary<string, OrientationErrorDefinition> Shared =
        new Dictionary<string, OrientationErrorDefinition>(StringComparer.Ordinal)
        {
            ["INVALID_SCHOOL_YEAR"] = new("INVALID_SCHOOL_YEAR",
                "الموسم الدراسي غير صالح. الصيغة المتوقعة: YYYY/YYYY.",
                OrientationSeverity.Warning, false, "validation", "shared", false),
            ["INVALID_RECORD"] = new("INVALID_RECORD",
                "لا توجد صفوف صالحة للاستيراد.",
                OrientationSeverity.Warning, false, "validation", "shared", true),
            ["DATABASE_ERROR"] = new("DATABASE_ERROR",
                "تعذر حفظ أو قراءة سجلات التوجيه من قاعدة البيانات.",
                OrientationSeverity.Error, true, "infrastructure", "shared", false),
            ["IMPORT_ROLLBACK"] = new("IMPORT_ROLLBACK",
                "تم التراجع عن عملية الاستيراد بسبب خطأ. لم تُطبَّق تغييرات هذه الدفعة.",
                OrientationSeverity.Error, true, "domain", "shared", true),
            ["LIST_LOAD_ERROR"] = new("LIST_LOAD_ERROR",
                "تعذر تحميل قائمة التوجيه.",
                OrientationSeverity.Error, true, "infrastructure", "shared", false),
            ["STATS_LOAD_ERROR"] = new("STATS_LOAD_ERROR",
                "تعذر تحميل إحصائيات التوجيه.",
                OrientationSeverity.Error, true, "infrastructure", "shared", false),
            ["SYNC_ERROR"] = new("SYNC_ERROR",
                "تعذر تسجيل تغييرات التوجيه للمزامنة. لم تُحفظ الدفعة.",
                OrientationSeverity.Error, true, "infrastructure", "shared", false),
            ["SCHOOL_YEAR_MISMATCH"] = new("SCHOOL_YEAR_MISMATCH",
                "سنة أحد الصفوف لا تطابق سنة الطلب.",
                OrientationSeverity.Warning, false, "validation", "shared", true),
        };

    public static readonly IReadOnlyDictionary<string, OrientationErrorDefinition> PageOnly =
        new Dictionary<string, OrientationErrorDefinition>(StringComparer.Ordinal)
        {
            ["FILE_READ_ERROR"] = new("FILE_READ_ERROR",
                "تعذر قراءة ملف التوجيه. تأكد من أن الملف غير تالف وأعد المحاولة.",
                OrientationSeverity.Error, true, "transport", "pageOnly", false),
            ["EMPTY_FILE"] = new("EMPTY_FILE",
                "ملف التوجيه فارغ أو لا يحتوي على بيانات قابلة للاستيراد. لم يُحفظ أي سجل.",
                OrientationSeverity.Warning, false, "validation", "pageOnly", true),
            ["UNSUPPORTED_FORMAT"] = new("UNSUPPORTED_FORMAT",
                "صيغة ملف التوجيه غير مدعومة. استخدم Excel أو CSV أو JSON (تصدير مسار). لم يُحفظ أي سجل.",
                OrientationSeverity.Warning, false, "validation", "pageOnly", false),
            ["INVALID_FILE_STRUCTURE"] = new("INVALID_FILE_STRUCTURE",
                "بنية ملف التوجيه غير صالحة أو تعذر التعرف على الأعمدة المطلوبة. لم يُحفظ أي سجل.",
                OrientationSeverity.Warning, false, "validation", "pageOnly", false),
            ["MISSING_STUDENT_CODE"] = new("MISSING_STUDENT_CODE",
                "رمز التلميذ (مسار) مفقود في أحد السجلات.",
                OrientationSeverity.Warning, false, "validation", "pageOnly", true),
            ["MISSING_ORIGIN_STREAM"] = new("MISSING_ORIGIN_STREAM",
                "الشعبة الأصلية مفقودة ولا يمكن استنتاجها من البدائل الموثقة.",
                OrientationSeverity.Warning, false, "validation", "pageOnly", true),
            ["INVALID_NUMERIC_VALUE"] = new("INVALID_NUMERIC_VALUE",
                "قيمة رقمية غير صالحة (المعدل أو الرتبة).",
                OrientationSeverity.Warning, false, "validation", "pageOnly", true),
            ["YEAR_RESPONSE_MISMATCH"] = new("YEAR_RESPONSE_MISMATCH",
                "تعارض الموسم الدراسي في استجابة الخادم. لم تُعرض بيانات غير موثوقة.",
                OrientationSeverity.Warning, true, "display", "pageOnly", true),
            ["STALE_RESPONSE"] = new("STALE_RESPONSE",
                "تغيّر الموسم أثناء التحميل. أُهملت الاستجابة القديمة.",
                OrientationSeverity.Info, true, "display", "pageOnly", false),
            ["CHART_RENDER_ERROR"] = new("CHART_RENDER_ERROR",
                "تعذر رسم المخططات. الجداول والإحصائيات النصية ما زالت متاحة.",
                OrientationSeverity.Warning, true, "display", "pageOnly", false),
        };

    public static OrientationErrorDefinition? GetDefinition(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        return Shared.TryGetValue(code, out var shared)
            ? shared
            : PageOnly.TryGetValue(code, out var page) ? page : null;
    }

    public static bool IsShared(string? code) => code is not null && Shared.ContainsKey(code);

    public static bool IsPageOnly(string? code) => code is not null && PageOnly.ContainsKey(code);
}

/// <summary>Orientation record for bulkUpsert/list (M9).</summary>
public sealed record OrientationRecord(
    string StudentCode,
    string SchoolYear,
    string? OriginStream,
    string? TargetStream,
    double? Average,
    int? Rank);

/// <summary>Stage-transition types from main/repos/stage-transition.js (M9).</summary>
public static class TransitionTypes
{
    public const string InterYear = "inter_year_progression";
    public const string IntraYear = "intra_year_reclassification";

    public static readonly IReadOnlyList<string> RealignableChildTables =
    [
        "grades", "absences", "correspondence",
        "student_files", "student_movements", "student_profile_data"
    ];
}
