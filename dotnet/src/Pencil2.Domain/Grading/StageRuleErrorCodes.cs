// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Error vocabulary ported from js/shared/errors/stage-rules-error-contract.js.
namespace Pencil2.Domain.Grading;

/// <summary>Stage-rule error codes. Mirrors the Electron StageRulesErrorContract.</summary>
public static class StageRuleErrorCodes
{
    public const string RulesUnavailable = "RULES_UNAVAILABLE";
    public const string MissingRule = "MISSING_RULE";
    public const string RulesInputInvalid = "RULES_INPUT_INVALID";
    public const string InvalidRuleVersion = "INVALID_RULE_VERSION";
    public const string ConfirmRequired = "CONFIRM_REQUIRED";
    public const string ReasonRequired = "REASON_REQUIRED";
    public const string CoefficientOutOfRange = "COEFFICIENT_OUT_OF_RANGE";
    public const string ExamCountOutOfRange = "EXAM_COUNT_OUT_OF_RANGE";
    public const string SubjectWeightOutOfRange = "SUBJECT_WEIGHT_OUT_OF_RANGE";
    public const string InvalidAverage = "INVALID_AVERAGE";

    /// <summary>Task 6: the signed-in role may not edit reference data.</summary>
    public const string Forbidden = "RULE_EDIT_FORBIDDEN";
    public const string UnknownMessage = "حدث خطأ في إدارة قواعد المرحلة.";

    private static readonly Dictionary<string, string> Messages = new()
    {
        [RulesUnavailable] = "لا تتوفر نسخة قواعد فعالة لهذه السنة الدراسية.",
        [MissingRule] = "لا توجد قاعدة معامل لهذه المادة.",
        [RulesInputInvalid] = "المدخلات غير صالحة — تحقق من اكتمال بيانات القواعد.",
        [InvalidRuleVersion] = "لا يمكن تعديل نسخة قواعد مغلقة.",
        [ConfirmRequired] = "هذا الإجراء يتطلب تأكيداً صريحاً.",
        [ReasonRequired] = "يجب إدخال سبب التعديل.",
        [CoefficientOutOfRange] = "قيمة المعامل خارج النطاق المسموح (من 1 إلى 20).",
        [ExamCountOutOfRange] = "عدد الفروض خارج النطاق المسموح (من 1 إلى 12).",
        [SubjectWeightOutOfRange] = "يجب أن تكون نسبتا الفروض والأنشطة بين 0 و100% ومجموعهما 100%.",
        [InvalidAverage] = "المعدل خارج النطاق المسموح (0–20).",
        [Forbidden] = "لا تملك صلاحية تعديل المعطيات المرجعية.",
    };

    public static string GetMessage(string? code) =>
        code is not null && Messages.TryGetValue(code, out string? message) ? message : UnknownMessage;

    public static StageRuleError Create(string code, object? details = null) =>
        new(code, GetMessage(code), details);
}

/// <summary>Structured domain error for stage-rule failures.</summary>
public sealed record StageRuleError(string Code, string Message, object? Details = null);
