//! The Rust port of `src/Pencil2.Application/Staff/SystemTagCatalog.cs`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};

const TIME_PREFIX: &str = "time::";

const TAG_TYPES: &[(&str, &str, &str)] = &[
    ("educational_activity", "نشاط تربوي", "🎓"),
    ("meeting", "اجتماع", "📋"),
    ("competition", "مسابقة", "🏆"),
    ("training", "تكوين / ورشة", "📝"),
    ("inspection", "زيارة تفتيشية", "🔍"),
    ("field_trip", "خرجة دراسية", "📍"),
    ("early_release", "خروج مبكر", "⏰"),
    ("short_session", "حصة ناقصة", "📉"),
    ("cancelled_session", "إلغاء حصة", "🚫"),
    ("cultural_activity", "نشاط ثقافي", "🎭"),
    ("sports_activity", "نشاط رياضي", "🏃"),
    ("disciplinary_council", "مجلس انضباطي", "⚖️"),
    ("school_incident", "حادثة مدرسية", "🚨"),
    ("holiday", "عطلة / توقف", "🏖️"),
    ("strike", "إضراب", "✊"),
    ("exam", "امتحان", "📝"),
    ("official_visit", "زيارة رسمية", "🏛️"),
    ("other", "أخرى", "📌"),
];

const TAG_DETAILS: &[(&str, &str, &str)] = &[
    (
        "educational_activity",
        "عنوان النشاط",
        "مثال: نشاط بيئي حول إعادة التدوير...",
    ),
    (
        "cultural_activity",
        "عنوان النشاط",
        "مثال: مسابقة في القراءة...",
    ),
    ("sports_activity", "عنوان النشاط", "مثال: دوري كرة القدم..."),
    ("inspection", "اسم المفتش", "اسم المفتش التربوي..."),
    ("meeting", "موضوع الاجتماع", "مثال: مجلس القسم..."),
    (
        "competition",
        "اسم المسابقة",
        "مثال: الأولمبياد الجهوية للرياضيات...",
    ),
    ("training", "موضوع التكوين", "مثال: ورشة الرقمنة..."),
    ("field_trip", "وجهة الخرجة", "مثال: زيارة متحف..."),
    (
        "disciplinary_council",
        "موضوع المجلس",
        "مثال: اسم التلميذ...",
    ),
    (
        "school_incident",
        "وصف الحادثة",
        "مثال: سقوط تلميذ في الساحة...",
    ),
    ("holiday", "تفاصيل", "مثال: عطلة الربيع..."),
    ("strike", "تفاصيل", "مثال: إضراب وطني..."),
    ("exam", "اسم الامتحان", "مثال: الامتحان الموحد المحلي..."),
    (
        "official_visit",
        "تفاصيل الزيارة",
        "مثال: زيارة المدير الإقليمي...",
    ),
    ("early_release", "السبب", "سبب الخروج المبكر..."),
    ("short_session", "تفاصيل", "تفاصيل إضافية..."),
    ("cancelled_session", "السبب", "سبب الإلغاء..."),
    ("other", "تفاصيل", "تفاصيل إضافية..."),
];

fn find_tag(key: Option<&str>) -> Option<(&'static str, &'static str, &'static str)> {
    let k = key?;
    TAG_TYPES
        .iter()
        .copied()
        .find(|&(candidate, _, _)| candidate == k)
}

/// Port of `Find` (`src/Pencil2.Application/Staff/SystemTagCatalog.cs:65`).
pub fn find(key: Option<String>) -> Result<Option<Value>, String> {
    Ok(find_tag(key.as_deref()).map(|(k, label, icon)| {
        json!({
            "Key": k,
            "Label": label,
            "Icon": icon,
        })
    }))
}

/// Port of `Label` (`src/Pencil2.Application/Staff/SystemTagCatalog.cs:69`).
pub fn label(key: Option<String>) -> Result<String, String> {
    if let Some((_, lbl, _)) = find_tag(key.as_deref()) {
        Ok(lbl.to_string())
    } else {
        Ok(key.unwrap_or_default())
    }
}

/// Port of `Detail` (`src/Pencil2.Application/Staff/SystemTagCatalog.cs:72`).
pub fn detail(key: Option<String>) -> Result<Value, String> {
    let found = key.as_deref().and_then(|k| {
        TAG_DETAILS
            .iter()
            .find(|&&(candidate, _, _)| candidate == k)
            .map(|&(_, lbl, ph)| (lbl, ph))
    });
    let (lbl, ph) = found.unwrap_or(("تفاصيل", "تفاصيل إضافية..."));
    Ok(json!({
        "Label": lbl,
        "Placeholder": ph,
    }))
}

/// Port of `Format` (`src/Pencil2.Application/Staff/SystemTagCatalog.cs:98`).
pub fn format(event_time: Option<String>, title: Option<String>) -> Result<Option<String>, String> {
    let time = event_time
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty());
    let text = title.as_deref().map(str::trim).unwrap_or("");
    if let Some(t) = time {
        return Ok(Some(format!("{TIME_PREFIX}{t}|{text}")));
    }
    Ok(if text.is_empty() {
        None
    } else {
        Some(text.to_string())
    })
}

/// Port of `Parse` (`src/Pencil2.Application/Staff/SystemTagCatalog.cs:110`).
pub fn parse(details: Option<String>) -> Result<Value, String> {
    let Some(raw) = details else {
        return Ok(json!([null, null]));
    };
    let value = raw.trim();
    if value.is_empty() {
        return Ok(json!([null, null]));
    }
    let Some(payload) = value.strip_prefix(TIME_PREFIX) else {
        return Ok(json!([null, value]));
    };
    let Some((raw_time, raw_title)) = payload.split_once('|') else {
        return Ok(json!([
            if payload.is_empty() {
                None
            } else {
                Some(payload)
            },
            null
        ]));
    };
    let time = raw_time.trim();
    let title = raw_title.trim();
    Ok(json!([
        if time.is_empty() { None } else { Some(time) },
        if title.is_empty() { None } else { Some(title) },
    ]))
}
