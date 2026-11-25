namespace Pencil2.Domain.Profile;

public sealed record ProfileFieldOption(string Value, string LabelAr, string Tone);

public static class ProfileFieldOptions
{
    public static readonly IReadOnlyList<string> ScaleLabels = ["سيء جداً", "ضعيف", "متوسط", "جيد", "ممتاز"];
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ProfileFieldOption>> Groups =
        new Dictionary<string, IReadOnlyList<ProfileFieldOption>>(StringComparer.Ordinal)
        {
            ["current_stream"] =
            [
                new("tc_sci", "جذع مشترك علمي", "neutral"),
                new("tc_lit", "جذع مشترك آداب وعلوم إنسانية", "neutral"),
                new("sm_a", "علوم رياضية أ", "neutral"),
                new("sm_b", "علوم رياضية ب", "neutral"),
                new("sp", "علوم فيزيائية", "neutral"),
                new("svt", "علوم الحياة والأرض", "neutral"),
                new("se", "علوم تجريبية (أولى باك)", "neutral"),
                new("eco", "علوم اقتصادية", "neutral"),
                new("gc", "علوم التدبير المحاسباتي", "neutral"),
                new("lettres", "آداب", "neutral"),
                new("sh", "علوم إنسانية", "neutral"),
                new("tech", "تكنولوجيات", "neutral"),
                new("other", "أخرى", "neutral"),
            ],
            ["eco_status"] =
            [
                new("good", "ميسور", "neutral"),
                new("avg", "متوسط", "neutral"),
                new("poor", "هش", "neutral"),
                new("vpoor", "فقر مدقع", "neutral"),
            ],
            ["income_source"] =
            [
                new("stable", "موظف / دائم", "neutral"),
                new("unstable", "غير منتظم", "neutral"),
                new("none", "بدون دخل", "neutral"),
            ],
            ["transport"] =
            [
                new("walk", "مشياً", "neutral"),
                new("bus", "حافلة عامة", "neutral"),
                new("private", "سيارة خاصة", "neutral"),
                new("bike", "دراجة", "neutral"),
                new("other", "أخرى", "neutral"),
            ],
            ["support_programs"] =
            [
                new("tayssir", "تيسير (مكيف / مساعدة مالية)", "neutral"),
                new("boarding", "داخلية / إيواء", "neutral"),
                new("meal", "وجبة مدرسية", "neutral"),
                new("transport", "نقل مدرسي", "neutral"),
                new("scholarship", "منحة دراسية", "neutral"),
            ],
            ["unmet_needs"] =
            [
                new("supplies", "أدوات مدرسية", "neutral"),
                new("clothing", "ملابس / تجهيزات", "neutral"),
                new("allowance", "مصروف يومي", "neutral"),
                new("books", "كتب مدرسية", "neutral"),
                new("internet", "إنترنت / حاسوب", "neutral"),
            ],
            ["family_status"] =
            [
                new("complete", "أسرة مكتملة", "neutral"),
                new("divorced", "مطلقون", "neutral"),
                new("widow", "أرملة / أرمل", "neutral"),
                new("absent", "أحد الوالدين غائب", "neutral"),
            ],
            ["parents_edu"] =
            [
                new("high", "عالٍ", "neutral"),
                new("mid", "متوسط", "neutral"),
                new("low", "ابتدائي", "neutral"),
                new("none", "بدون تعليم", "neutral"),
            ],
            ["housing"] =
            [
                new("good", "ملائمة", "neutral"),
                new("crowded", "مكتظة", "neutral"),
                new("bad", "غير لائقة", "neutral"),
            ],
            ["study_place"] =
            [
                new("yes", "نعم", "neutral"),
                new("no", "لا", "neutral"),
                new("partial", "أحياناً", "neutral"),
            ],
            ["teachers_rel"] =
            [
                new("good", "جيدة", "neutral"),
                new("neutral", "عادية", "neutral"),
                new("bad", "متوترة", "neutral"),
            ],
            ["peers_rel"] =
            [
                new("good", "جيدة", "neutral"),
                new("neutral", "عادية", "neutral"),
                new("bad", "متوترة", "neutral"),
            ],
            ["social_risks"] =
            [
                new("vagrancy", "تشرد / تسكع", "red"),
                new("bad_company", "رفقاء سوء", "red"),
                new("child_labor", "عمل خارجي للتلميذ", "amber"),
                new("domestic_violence", "عنف داخل الأسرة", "amber"),
                new("neglect", "إهمال أسري", "amber"),
                new("harassment", "تحرش / تنمر", "purple"),
                new("bereavement", "وفاة في الأسرة", "purple"),
                new("recent_move", "انتقال حديث", "blue"),
            ],
            ["health_gen"] =
            [
                new("good", "جيدة", "neutral"),
                new("avg", "متوسطة", "neutral"),
                new("bad", "ضعيفة", "neutral"),
            ],
            ["disability"] =
            [
                new("none", "لا يوجد", "neutral"),
                new("yes", "نعم", "neutral"),
            ],
            ["learning_disorders"] =
            [
                new("dyslexia", "عسر القراءة (Dyslexie)", "amber"),
                new("dysgraphia", "عسر الكتابة", "amber"),
                new("adhd", "TDAH (فرط النشاط)", "amber"),
                new("low_vision", "ضعف البصر", "amber"),
                new("low_hearing", "ضعف السمع", "amber"),
                new("speech", "اضطراب الكلام", "amber"),
                new("motor", "إعاقة حركية", "amber"),
            ],
            ["sleep"] =
            [
                new("good", "كافٍ", "neutral"),
                new("avg", "متقطع", "neutral"),
                new("bad", "غير كافٍ", "neutral"),
            ],
            ["nutrition"] =
            [
                new("good", "جيدة", "neutral"),
                new("avg", "متوسطة", "neutral"),
                new("bad", "غير كافية", "neutral"),
            ],
            ["substances"] =
            [
                new("smoking", "تدخين", "red"),
                new("drugs", "مخدرات", "red"),
                new("alcohol", "كحول", "red"),
                new("digital_addiction", "إدمان رقمي مفرط", "red"),
            ],
            ["treatment"] =
            [
                new("yes", "نعم", "neutral"),
                new("no", "لا", "neutral"),
            ],
            ["psych_symptoms"] =
            [
                new("anxiety", "قلق واضح", "purple"),
                new("depression", "اكتئاب / حزن دائم", "purple"),
                new("aggression", "عدوانية", "purple"),
                new("withdrawal", "انسحاب اجتماعي", "purple"),
                new("crying", "بكاء متكرر", "purple"),
                new("negative_thoughts", "أفكار سلبية", "purple"),
                new("self_harm", "إيذاء الذات", "red"),
                new("suicidal_ideation", "أفكار انتحارية", "red"),
                new("psychosis", "أعراض ذهانية", "red"),
                new("dissociation", "تفارق / انفصال", "red"),
                new("anger", "نوبات غضب", "purple"),
                new("concentration", "صعوبات تركيز", "amber"),
                new("distraction", "شرود ذهني", "amber"),
                new("exam_stress", "ضغط الامتحانات", "amber"),
                new("lost_future", "توهان في المستقبل", "blue"),
            ],
            ["psych_support"] =
            [
                new("yes", "نعم", "neutral"),
                new("no", "لا", "neutral"),
            ],
            ["psych_referral"] =
            [
                new("yes", "نعم", "neutral"),
                new("no", "لا", "neutral"),
                new("maybe", "ربما", "neutral"),
            ],
            ["actions_taken"] =
            [
                new("student_interview", "مقابلة التلميذ", "blue"),
                new("family_notice", "إخبار الأسرة", "blue"),
                new("counselor_ref", "إحالة للمرشد التربوي", "blue"),
                new("academic_support", "دعم دراسي", "blue"),
                new("class_council", "اجتماع مجلس القسم", "blue"),
                new("social_worker", "إحالة للمساعد الاجتماعي", "teal"),
                new("economic_aid", "طلب دعم اقتصادي", "teal"),
                new("psych_ref", "إحالة لأخصائي نفسي", "purple"),
                new("formal_warning", "إنذار رسمي", "red"),
            ],
        };
}
