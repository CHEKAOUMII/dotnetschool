//! The Rust port of `src/Pencil2.Application/Grades/SubjectAveraging.cs`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};

const ACTIVITY_MARKER: &str = "الأنشطة المندمجة";

const TABLE: &[(&str, f64, f64)] = &[
    ("الفلسفة", 0.75, 0.25),
    ("philosophie", 0.75, 0.25),
    ("التاريخ والجغرافيا", 0.75, 0.25),
    ("الرياضيات", 1.0, 0.0),
    ("mathematiques", 1.0, 0.0),
    ("maths", 1.0, 0.0),
    ("math", 1.0, 0.0),
    ("اللغة الفرنسية", 0.8, 0.2),
    ("الفرنسية", 0.8, 0.2),
    ("francais", 0.8, 0.2),
    ("الفيزياء والكيمياء", 0.75, 0.25),
    ("الفيزياء", 0.75, 0.25),
    ("physique", 0.75, 0.25),
    ("اللغة العربية", 0.75, 0.25),
    ("العربية", 0.75, 0.25),
    ("علوم الحياة والأرض", 0.75, 0.25),
    ("svt", 0.75, 0.25),
    ("اللغة الأجنبية الثانية", 0.6, 0.4),
    ("الإنجليزية", 0.6, 0.4),
    ("الانجليزية", 0.6, 0.4),
    ("anglais", 0.6, 0.4),
    ("english", 0.6, 0.4),
    ("الإسبانية", 0.6, 0.4),
    ("espagnol", 0.6, 0.4),
    ("الألمانية", 0.6, 0.4),
    ("allemand", 0.6, 0.4),
    ("الإيطالية", 0.6, 0.4),
    ("italien", 0.6, 0.4),
    ("التربية الإسلامية", 0.75, 0.25),
    ("التربية الاسلامية", 0.75, 0.25),
    ("الاجتماعيات", 0.75, 0.25),
    ("التربية البدنية", 0.75, 0.25),
    ("التربية البدنية والرياضية", 0.75, 0.25),
    ("eps", 0.75, 0.25),
    ("المعلوميات", 0.75, 0.25),
    ("الإعلاميات", 0.75, 0.25),
    ("informatique", 0.75, 0.25),
    ("علوم المهندس", 0.75, 0.25),
    ("الاقتصاد والتدبير", 0.75, 0.25),
    ("الاقتصاد", 0.75, 0.25),
    ("المحاسبة والرياضيات المالية", 0.75, 0.25),
    ("القانون", 0.75, 0.25),
    ("traduction", 0.75, 0.25),
    ("المواظبة والسلوك", 1.0, 0.0),
    ("المواظبة و السلوك", 1.0, 0.0),
];

fn trim_end_ws(s: &str) -> &str {
    s.trim_end_matches(char::is_whitespace)
}

fn is_exam_digit(ch: char) -> bool {
    ch.is_ascii_digit() || ('\u{0660}'..='\u{0669}').contains(&ch)
}

fn strip_trailing_parens(s: &str, mode: u8) -> &str {
    let trimmed = trim_end_ws(s);
    let Some(before_close) = trimmed.strip_suffix(')') else {
        return s;
    };
    let rest = match mode {
        0 => {
            let inner = trim_end_ws(before_close);
            let before_digits = inner.trim_end_matches(is_exam_digit);
            if before_digits.len() == inner.len() {
                return s;
            }
            let inner2 = trim_end_ws(before_digits);
            let Some(after_fard) = inner2.strip_suffix("فرض") else {
                return s;
            };
            trim_end_ws(after_fard)
        }
        1 => {
            let Some(b1) = trim_end_ws(before_close).strip_suffix("الشفهي") else {
                return s;
            };
            let b2 = trim_end_ws(b1);
            if b2.len() == b1.len() {
                return s;
            }
            let Some(b3) = b2.strip_suffix("الفرض") else {
                return s;
            };
            trim_end_ws(b3)
        }
        _ => {
            let Some(b1) = before_close.strip_suffix(ACTIVITY_MARKER) else {
                return s;
            };
            b1
        }
    };
    let Some(before_open) = rest.strip_suffix('(') else {
        return s;
    };
    trim_end_ws(before_open)
}

fn strip_trailing_dash_suffix(s: &str) -> &str {
    let trimmed = trim_end_ws(s);
    let candidate = if let Some(b) = trimmed
        .strip_suffix("الأول")
        .or_else(|| trimmed.strip_suffix("الاول"))
        .or_else(|| trimmed.strip_suffix("الثاني"))
        .or_else(|| trimmed.strip_suffix("الثالث"))
    {
        trim_end_ws(b).strip_suffix("الفرض")
    } else if trimmed.ends_with(is_exam_digit) {
        let before_d = trimmed.trim_end_matches(is_exam_digit);
        let b_ws = trim_end_ws(before_d);
        b_ws.strip_suffix("الفرض")
            .or_else(|| b_ws.strip_suffix("التقييم"))
            .or(Some(b_ws).filter(|x| x.ends_with("التقييم")))
    } else if let Some(b) = trimmed.strip_suffix("المندمجة") {
        let b2 = trim_end_ws(b);
        if b2.len() < b.len() {
            b2.strip_suffix("الأنشطة")
        } else {
            None
        }
    } else {
        trimmed.strip_suffix("التقييم")
    };

    let Some(before_label) = candidate else {
        return s;
    };
    let before_dash = trim_end_ws(before_label);
    let Some(dash_ch) = before_dash.chars().next_back() else {
        return s;
    };
    if !matches!(dash_ch, '—' | '–' | '-') {
        return s;
    }
    trim_end_ws(&before_dash[..before_dash.len() - dash_ch.len_utf8()])
}

fn eq_ordinal_ignore_case(a: &str, b: &str) -> bool {
    a.chars().count() == b.chars().count()
        && a.chars().zip(b.chars()).all(|(ca, cb)| {
            ca == cb || (ca.is_ascii() && cb.is_ascii() && ca.eq_ignore_ascii_case(&cb))
        })
}

/// Port of `BaseSubject` (`src/Pencil2.Application/Grades/SubjectAveraging.cs:19`).
pub fn base_subject(subject: Option<String>) -> Result<String, String> {
    // INFALLIBLE: pure suffix stripping and whitespace trim.
    let s = subject.as_deref().unwrap_or("").trim();
    let s1 = strip_trailing_parens(s, 0);
    let s2 = strip_trailing_parens(s1, 1);
    let s3 = strip_trailing_parens(s2, 2);
    let s4 = strip_trailing_dash_suffix(s3);
    Ok(s4.trim().to_string())
}

/// Port of `IsActivity` (`src/Pencil2.Application/Grades/SubjectAveraging.cs:35`).
pub fn is_activity(subject: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: substring check for activity marker.
    Ok(subject.as_deref().unwrap_or("").contains(ACTIVITY_MARKER))
}

/// Port of `NormalizeSubjectName` (`src/Pencil2.Application/Grades/SubjectAveraging.cs:42`).
pub fn normalize_subject_name(subject: Option<String>) -> Result<String, String> {
    // INFALLIBLE: delegates to base_subject.
    base_subject(subject)
}

/// Port of `Lookup` (`src/Pencil2.Application/Grades/SubjectAveraging.cs:212`).
pub fn lookup(base_subject_name: Option<String>) -> Result<Value, String> {
    // INFALLIBLE: constant lookup returning 2-element weight tuple.
    let key = base_subject_name.as_deref().unwrap_or("").trim();
    let (exam, activity) = TABLE
        .iter()
        .find(|&&(k, _, _)| eq_ordinal_ignore_case(k, key))
        .map_or((0.75, 0.25), |&(_, e, a)| (e, a));
    Ok(json!([exam, activity]))
}
