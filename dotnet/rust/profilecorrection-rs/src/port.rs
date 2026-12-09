//! The Rust port of `src/Pencil2.Application/Profile/ProfileCorrection.cs`.

#![forbid(unsafe_code)]

use std::fmt::Write as _;

use pencil2_grading_catalog::push_dotnet_json_escaped;
use sha2::{Digest, Sha256};

/// Port of `FingerprintAbsent` (`src/Pencil2.Application/Profile/ProfileCorrection.cs:104`).
pub fn fingerprint_absent(
    student_id: i64,
    student_code: String,
    school_year: String,
    cycle_code: String,
    tab_key: String,
) -> Result<String, String> {
    let mut json = String::from("{\"present\":false,\"StudentId\":");
    let _ = write!(json, "{student_id}");
    json.push_str(",\"StudentCode\":");
    push_dotnet_json_escaped(&mut json, &student_code);
    json.push_str(",\"SchoolYear\":");
    push_dotnet_json_escaped(&mut json, &school_year);
    json.push_str(",\"CycleCode\":");
    push_dotnet_json_escaped(&mut json, &cycle_code);
    json.push_str(",\"TabKey\":");
    push_dotnet_json_escaped(&mut json, &tab_key);
    json.push('}');

    let digest = Sha256::digest(json.as_bytes());
    let mut hex = String::with_capacity(digest.len() * 2);
    for byte in digest {
        let _ = write!(hex, "{byte:02X}");
    }
    Ok(hex)
}

/// Port of `GetTabLabel` (`src/Pencil2.Application/Profile/ProfileCorrection.cs:174`).
pub fn get_tab_label(tab_key: String) -> Result<String, String> {
    let label = match tab_key.as_str() {
        "economic" => "الجانب الاقتصادي",
        "social" => "الجانب الاجتماعي",
        "health" => "الجانب الصحي والنفسي",
        "followup" => "المواظبة والتتبع الفردي",
        "guidance" => "التوجيه الدراسي والمهني",
        _ => return Ok(tab_key),
    };
    Ok(label.to_string())
}

/// Port of `GetFieldLabel` (`src/Pencil2.Application/Profile/ProfileCorrection.cs:184`).
pub fn get_field_label(tab_key: String, field_key: String) -> Result<String, String> {
    let label = match (tab_key.as_str(), field_key.as_str()) {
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

        _ => return Ok(field_key),
    };
    Ok(label.to_string())
}
