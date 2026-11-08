using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public sealed record ProfileCorrectionRequest(
    int StudentId,
    string StudentCode,
    string SchoolYear,
    string CycleCode,
    string TabKey,
    DateTime? ExpectedUpdatedAt,
    string ExpectedStateHash,
    string ProposedDataJson,
    string Reason);

public sealed record ProfileCorrectionSnapshot(
    int StudentId,
    string StudentCode,
    string StudentName,
    string SchoolYear,
    string CycleCode,
    string TabKey,
    bool Exists,
    int? Id,
    string? DataJson,
    string? UpdatedBy,
    DateTime? CreatedAt,
    DateTime? UpdatedAt,
    string StateHash);

public interface IProfileCorrectionStore
{
    Task<ProfileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string tabKey, CancellationToken ct = default);

    Task CorrectAsync(ProfileCorrectionRequest request, CancellationToken ct = default);
}

public static class ProfileCorrection
{
    public const string Operation = "profile.tab.update";

    public static CorrectionOperation For(ProfileCorrectionRequest request, string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        string proposedJsonSha256 = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.ProposedDataJson ?? "{}")));

        byte[] digestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            request.TabKey,
            request.StudentId,
            request.ExpectedStateHash,
            request.ExpectedUpdatedAt,
            ProposedJsonSha256 = proposedJsonSha256,
        });

        string inputDigest = Convert.ToHexString(SHA256.HashData(digestBytes));

        return new CorrectionOperation(
            Operation,
            request.SchoolYear,
            cycleCode,
            Capability.ProfileWrite,
            new CorrectionTarget(
                "StudentProfileData",
                $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}",
                InputDigest: inputDigest));
    }

    public static string Fingerprint(StudentProfileData row)
    {
        ArgumentNullException.ThrowIfNull(row);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            row.Id,
            row.StudentId,
            row.StudentCode,
            row.SchoolYear,
            row.CycleCode,
            row.TabKey,
            row.DataJson,
            row.UpdatedBy,
            row.CreatedAt,
            row.UpdatedAt,
            row.DeletedAt,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string FingerprintAbsent(int studentId, string studentCode, string schoolYear, string cycleCode, string tabKey)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            present = false,
            StudentId = studentId,
            StudentCode = studentCode,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            TabKey = tabKey,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static void Validate(ProfileCorrectionRequest request, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.StudentId <= 0)
        {
            throw new ArgumentException("Student ID must be positive.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            throw new ArgumentException("Student code is required.", nameof(request));
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        if (clock is not null)
        {
            string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
            if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
            {
                throw new BusinessRuleException(
                    "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
            }
        }

        if (string.IsNullOrWhiteSpace(request.CycleCode))
        {
            throw new ArgumentException("Cycle code is required.", nameof(request));
        }

        if (!ProfileTabs.IsKnownTab(request.TabKey))
        {
            throw new ArgumentException($"Unknown tab key: {request.TabKey}", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.ExpectedStateHash))
        {
            throw new ArgumentException("Expected state hash is required.", nameof(request));
        }

        SaveTabResult sanitizeResult = ProfileTabSanitizer.Sanitize(
            request.TabKey, request.ProposedDataJson, out string sanitized);
        if (!sanitizeResult.Ok)
        {
            throw new BusinessRuleException(
                sanitizeResult.Error ?? "بيانات التبويب غير صالحة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }

        if (!string.Equals(sanitized, request.ProposedDataJson, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "بيانات التبويب المقترحة يجب أن تكون منقحة ومجمدة.",
                StageRuleErrorCodes.RulesInputInvalid);
        }
    }

    public static string GetTabLabel(string tabKey) => tabKey switch
    {
        "economic" => "الجانب الاقتصادي",
        "social" => "الجانب الاجتماعي",
        "health" => "الجانب الصحي والنفسي",
        "followup" => "المواظبة والتتبع الفردي",
        "guidance" => "التوجيه الدراسي والمهني",
        _ => tabKey,
    };

    public static string GetFieldLabel(string tabKey, string fieldKey) => (tabKey, fieldKey) switch
    {
        ("economic", "eco_status") => "الوضع الاقتصادي العام",
        ("economic", "income_source") => "مصدر الدخل الأساسي",
        ("economic", "family_size") => "عدد أفراد الأسرة",
        ("economic", "schooling_children") => "عدد الأبناء في التمدرس",
        ("economic", "distance_km") => "مسافة المنزل (كم)",
        ("economic", "transport") => "وسيلة التنقل",
        ("economic", "support_programs") => "برامج الدعم",
        ("economic", "unmet_needs") => "الاحتياجات غير المغطاة",
        ("economic", "notes") => "ملاحظات اقتصادية",

        ("social", "family_status") => "الوضع الأسري",
        ("social", "parents_edu") => "المستوى التعليمي للوالدين",
        ("social", "housing") => "مساحة السكن",
        ("social", "study_place") => "مكان للمراجعة بالمنزل",
        ("social", "teachers_rel") => "العلاقة مع الأساتذة",
        ("social", "peers_rel") => "العلاقة مع الزملاء",
        ("social", "social_risks") => "المخاطر الاجتماعية",
        ("social", "notes") => "ملاحظات اجتماعية",

        ("health", "health_gen") => "الحالة الصحية العامة",
        ("health", "disability") => "إعاقة أو احتياج خاص",
        ("health", "learning_disorders") => "صعوبات التعلم والإعاقات",
        ("health", "sleep") => "النوم",
        ("health", "nutrition") => "التغذية",
        ("health", "substances") => "السلوكيات المؤثرة على الصحة",
        ("health", "chronic") => "أمراض مزمنة",
        ("health", "treatment") => "يتلقى علاجاً",
        ("health", "mood") => "الحالة المزاجية (1-5)",
        ("health", "motivation") => "الدافعية (1-5)",
        ("health", "confidence") => "الثقة بالنفس (1-5)",
        ("health", "psych_symptoms") => "الأعراض النفسية",
        ("health", "psych_support") => "دعم نفسي حالي",
        ("health", "psych_referral") => "الحاجة إلى إحالة",
        ("health", "health_notes") => "ملاحظات صحية",
        ("health", "psych_notes") => "ملاحظات نفسية",

        ("followup", "guardian_name") => "اسم ولي الأمر",
        ("followup", "guardian_phone") => "هاتف ولي الأمر",
        ("followup", "calls_count") => "عدد الاتصالات",
        ("followup", "meetings_count") => "عدد اللقاءات",
        ("followup", "last_contact") => "آخر اتصال",
        ("followup", "next_date") => "تاريخ المتابعة القادمة",
        ("followup", "actions_taken") => "الإجراءات المتخذة",
        ("followup", "interview_notes") => "ملاحظات المقابلة",
        ("followup", "plan_notes") => "خطة التدخل",

        ("guidance", "current_stream") => "الشعبة الحالية",
        ("guidance", "lit_arabic") => "اللغة العربية",
        ("guidance", "lit_french") => "اللغة الفرنسية",
        ("guidance", "lit_english") => "اللغة الإنجليزية",
        ("guidance", "lit_philosophy") => "الفلسفة",
        ("guidance", "lit_history") => "التاريخ والجغرافيا",
        ("guidance", "sci_math") => "الرياضيات",
        ("guidance", "sci_physics") => "الفيزياء والكيمياء",
        ("guidance", "sci_svt") => "علوم الحياة والأرض",
        ("guidance", "notes") => "ملاحظات وتوصيات التوجيه",

        _ => fieldKey,
    };

    public static string FormatFieldValue(string fieldKey, JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "—";
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var items = element.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .ToList();
            if (items.Count == 0)
            {
                return "—";
            }
            if (ProfileFieldOptions.Groups.TryGetValue(fieldKey, out var options))
            {
                var labels = items.Select(val => options.FirstOrDefault(o => o.Value == val)?.LabelAr ?? val);
                return string.Join("، ", labels);
            }
            return string.Join("، ", items);
        }

        string raw = element.ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        if (ProfileFieldOptions.Groups.TryGetValue(fieldKey, out var groupOptions))
        {
            var match = groupOptions.FirstOrDefault(o => o.Value == raw);
            return match?.LabelAr ?? raw;
        }

        return raw;
    }
}
