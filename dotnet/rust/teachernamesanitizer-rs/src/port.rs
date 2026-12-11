//! The Rust port of `src/Pencil2.Application/Staff/TeacherNameSanitizer.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{is_unicode_decimal_digit, to_lower_invariant};
use unicode_normalization::UnicodeNormalization;

const INVALID_EXACT_RAW: &[&str] = &[
    "teacher",
    "teachername",
    "enseignant",
    "prof",
    "professeur",
    "استاذ",
    "الاستاذ",
    "الأستاذ",
    "اساتذ",
    "ملاحظات",
    "ملاحظة",
    "ملاحظاتالاستاذ",
    "ملاحظاتالأستاذ",
    "notes",
    "note",
    "observation",
    "observations",
    "comment",
    "comments",
    "remarque",
    "remarques",
    "غيرمحدد",
    "unknown",
    "na",
    "n/a",
];

const INVALID_CONTAINS: &[&str] = &[
    "ملاحظات",
    "ملاحظة",
    "observation",
    "comment",
    "remarque",
    "notes",
    "note",
];

fn collapse_whitespace(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut in_ws = false;
    for ch in s.chars() {
        if ch.is_whitespace() {
            if !in_ws {
                out.push(' ');
                in_ws = true;
            }
        } else {
            out.push(ch);
            in_ws = false;
        }
    }
    out
}

fn is_pure_number(raw: &str) -> bool {
    let mut chars = raw.chars().peekable();
    let mut lead_digits = 0_usize;
    while chars.peek().is_some_and(|&ch| is_unicode_decimal_digit(ch)) {
        chars.next();
        lead_digits += 1;
    }
    if lead_digits == 0 {
        return false;
    }
    match chars.next() {
        None => true,
        Some('.' | ',') => {
            let mut tail_digits = 0_usize;
            for ch in chars {
                if is_unicode_decimal_digit(ch) {
                    tail_digits += 1;
                } else {
                    return false;
                }
            }
            tail_digits > 0
        }
        Some(_) => false,
    }
}

fn is_class_code(raw: &str) -> bool {
    let compact: String = raw.chars().filter(|ch| !ch.is_whitespace()).collect();
    let bytes = compact.as_bytes();
    let rest = if bytes.len() >= 3 && bytes[..3].eq_ignore_ascii_case(b"TCS") {
        &compact[3..]
    } else if bytes.len() >= 4
        && (bytes[0] == b'1' || bytes[0] == b'2')
        && bytes[1..4].eq_ignore_ascii_case(b"BAC")
    {
        let mut i = 4;
        while i < bytes.len() && bytes[i].is_ascii_alphabetic() {
            i += 1;
        }
        &compact[i..]
    } else {
        return false;
    };

    let after_sep = rest
        .strip_prefix('-')
        .or_else(|| rest.strip_prefix('_'))
        .unwrap_or(rest);
    after_sep.chars().all(is_unicode_decimal_digit)
}

/// Port of `Sanitize` (`src/Pencil2.Application/Staff/TeacherNameSanitizer.cs:19`).
pub fn sanitize(value: Option<String>) -> Result<String, String> {
    let replaced = value.unwrap_or_default().replace('_', " ");
    let collapsed = collapse_whitespace(&replaced);
    let raw = collapsed.trim();
    if raw.is_empty() || is_pure_number(raw) || is_class_code(raw) {
        return Ok(String::new());
    }

    let normalized = normalize_loose_str(raw);
    if normalized.is_empty() {
        return Ok(String::new());
    }

    if INVALID_EXACT_RAW
        .iter()
        .any(|&entry| normalize_loose_str(entry) == normalized)
    {
        return Ok(String::new());
    }

    if INVALID_CONTAINS
        .iter()
        .any(|&token| normalized.contains(token))
    {
        return Ok(String::new());
    }

    Ok(raw.to_string())
}

fn normalize_loose_str(text: &str) -> String {
    if text.is_empty() {
        return String::new();
    }

    let mut stripped_combining = String::with_capacity(text.len());
    for ch in text.nfd() {
        if ('\u{0300}'..='\u{036F}').contains(&ch) {
            continue;
        }
        stripped_combining.push(ch);
    }

    let lowered = to_lower_invariant(stripped_combining.trim());
    let mut out = String::with_capacity(lowered.len());
    for ch in lowered.chars() {
        if ('\u{064B}'..='\u{065F}').contains(&ch) {
            continue;
        }
        if matches!(ch, 'a'..='z' | '0'..='9' | '\u{0600}'..='\u{06FF}') {
            out.push(ch);
        }
    }
    out
}

/// Port of `NormalizeLoose` (`src/Pencil2.Application/Staff/TeacherNameSanitizer.cs:70`).
pub fn normalize_loose(value: Option<String>) -> Result<String, String> {
    Ok(normalize_loose_str(value.as_deref().unwrap_or("")))
}
