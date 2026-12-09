//! The Rust port of `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcAssessments.cs`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};
use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const EXAM: &str = "exam";
const ACTIVITY: &str = "activity";
const IGNORED: &str = "ignored";

struct Assessment {
    marker: &'static str,
    code: &'static str,
    header_ar: &'static str,
    kind: &'static str,
    suffix: Option<&'static str>,
}

const ALL: &[Assessment] = &[
    Assessment {
        marker: "#1#",
        code: "EXAM_1",
        header_ar: "الفرض الأول",
        kind: EXAM,
        suffix: Some(" (فرض 1)"),
    },
    Assessment {
        marker: "#2#",
        code: "EXAM_2",
        header_ar: "الفرض الثاني",
        kind: EXAM,
        suffix: Some(" (فرض 2)"),
    },
    Assessment {
        marker: "#3#",
        code: "EXAM_3",
        header_ar: "الفرض الثالث",
        kind: EXAM,
        suffix: Some(" (فرض 3)"),
    },
    Assessment {
        marker: "#5#",
        code: "EXAM_4",
        header_ar: "الفرض الرابع",
        kind: EXAM,
        suffix: Some(" (فرض 4)"),
    },
    Assessment {
        marker: "#6#",
        code: "ORAL",
        header_ar: "الفرض الشفهي",
        kind: EXAM,
        suffix: Some(" (الفرض الشفهي)"),
    },
    Assessment {
        marker: "#4#",
        code: "ACTIVITIES",
        header_ar: "الأنشطة المندمجة",
        kind: ACTIVITY,
        suffix: Some(" (الأنشطة المندمجة)"),
    },
    Assessment {
        marker: "#100#",
        code: "",
        header_ar: "ملاحظات الأستاذ",
        kind: IGNORED,
        suffix: None,
    },
];

fn is_dotnet_ws(c: char) -> bool {
    matches!(
        get_general_category(c),
        GeneralCategory::SpaceSeparator
            | GeneralCategory::LineSeparator
            | GeneralCategory::ParagraphSeparator
    ) || matches!(
        c,
        '\u{0009}' | '\u{000A}' | '\u{000B}' | '\u{000C}' | '\u{000D}' | '\u{0085}'
    )
}

fn collapse_ws(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    let mut in_run = false;
    for c in value.chars() {
        if is_dotnet_ws(c) {
            if !in_run {
                out.push(' ');
                in_run = true;
            }
        } else {
            in_run = false;
            out.push(c);
        }
    }
    out
}

fn is_bidi(c: char) -> bool {
    matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}')
}

fn text_str(value: &str) -> String {
    let stripped: String = value.chars().filter(|c| !is_bidi(*c)).collect();
    collapse_ws(&stripped).trim().to_string()
}

fn push_lower_invariant(c: char, out: &mut String) {
    if c == '\u{0130}' {
        out.push(c);
        return;
    }
    let mut chars = c.to_lowercase();
    let Some(first) = chars.next() else {
        out.push(c);
        return;
    };
    if chars.next().is_some() {
        out.push(c);
    } else {
        out.push(first);
    }
}

fn fold_letter(c: char) -> char {
    match c {
        '\u{0623}' | '\u{0625}' | '\u{0622}' | '\u{0671}' => '\u{0627}',
        '\u{0624}' => '\u{0648}',
        '\u{0626}' | '\u{0649}' => '\u{064A}',
        '\u{0629}' => '\u{0647}',
        other => other,
    }
}

fn is_haraka_or_tatweel(c: char) -> bool {
    ('\u{064B}'..='\u{065F}').contains(&c) || c == '\u{0670}' || c == '\u{0640}'
}

fn is_key_char(c: char) -> bool {
    c.is_ascii_lowercase() || c.is_ascii_digit() || ('\u{0600}'..='\u{06FF}').contains(&c)
}

/// `ImportNormalizer.NormalizeKey`.
fn normalize_key(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    let text = text_str(raw);
    if text.is_empty() {
        return String::new();
    }
    let mut folded = String::new();
    for c in text.nfd() {
        if get_general_category(c) == GeneralCategory::NonspacingMark || is_haraka_or_tatweel(c) {
            continue;
        }
        folded.push(fold_letter(c));
    }
    let mut lower = String::new();
    for c in folded.chars() {
        push_lower_invariant(c, &mut lower);
    }
    lower.chars().filter(|c| is_key_char(*c)).collect()
}

fn to_json(item: &Assessment) -> Value {
    json!({
        "Marker": item.marker,
        "Code": item.code,
        "HeaderAr": item.header_ar,
        "Kind": item.kind,
        "LegacySuffix": item.suffix,
        "IsIgnored": item.kind == IGNORED,
        "IsActivity": item.kind == ACTIVITY,
    })
}

fn by_marker(marker: &str) -> Option<&'static Assessment> {
    ALL.iter().find(|item| item.marker == marker)
}

fn by_code(code: &str) -> Option<&'static Assessment> {
    ALL.iter()
        .find(|item| !item.code.is_empty() && item.code == code)
}

/// Port of `ResolveMarker` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcAssessments.cs:55`).
pub fn resolve_marker(marker: Option<String>) -> Result<Option<serde_json::Value>, String> {
    let key = marker.as_deref().unwrap_or("").trim();
    Ok(if key.is_empty() {
        None
    } else {
        by_marker(key).map(to_json)
    })
}

/// Port of `ResolveCode` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcAssessments.cs:64`).
pub fn resolve_code(code: Option<String>) -> Result<Option<serde_json::Value>, String> {
    let key = code.as_deref().unwrap_or("").trim();
    Ok(if key.is_empty() {
        None
    } else {
        by_code(key).map(to_json)
    })
}

/// Port of `HeaderMatches` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcAssessments.cs:77`).
pub fn header_matches(marker: Option<String>, header: Option<String>) -> Result<bool, String> {
    let key = marker.as_deref().unwrap_or("").trim();
    let Some(item) = by_marker(key) else {
        return Ok(false);
    };
    if item.kind == IGNORED {
        return Ok(true);
    }
    let expected = normalize_key(Some(item.header_ar));
    let actual = normalize_key(header.as_deref());
    Ok(!actual.is_empty() && actual == expected)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn markers_and_the_ignored_block() {
        let exam = resolve_marker(Some("#1#".to_string())).unwrap().unwrap();
        assert_eq!(exam["Code"], "EXAM_1");
        assert_eq!(exam["IsIgnored"], false);
        let notes = resolve_marker(Some(" #100# ".to_string()))
            .unwrap()
            .unwrap();
        assert_eq!(notes["Code"], "");
        assert_eq!(notes["IsIgnored"], true);
        assert!(resolve_marker(Some("#7#".to_string())).unwrap().is_none());
        assert!(resolve_code(Some("exam_1".to_string())).unwrap().is_none());
    }

    #[test]
    fn header_folds_alef_and_ignored_never_warns() {
        assert!(header_matches(Some("#1#".to_string()), Some("الفرض الاول".to_string())).unwrap());
        assert!(header_matches(Some("#100#".to_string()), None).unwrap());
        assert!(!header_matches(Some("#1#".to_string()), Some("".to_string())).unwrap());
    }
}
