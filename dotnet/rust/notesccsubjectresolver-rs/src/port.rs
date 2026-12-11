//! The Rust port of `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSubjectResolver.cs`.

#![forbid(unsafe_code)]

use std::collections::HashMap;
use std::sync::OnceLock;

use unicode_general_category::{GeneralCategory, get_general_category};

#[rustfmt::skip]
fn utf16_le(bytes: &[u8]) -> String {
    let (chunks, _) = bytes.as_chunks::<2>();
    String::from_utf16(&chunks.iter().copied().map(u16::from_le_bytes).collect::<Vec<_>>()).unwrap_or_default()
}

fn catalog() -> &'static HashMap<String, String> {
    static MAP: OnceLock<HashMap<String, String>> = OnceLock::new();
    MAP.get_or_init(|| {
        serde_json::from_str(&utf16_le(include_bytes!("../data/subject-catalog.utf16")))
            .unwrap_or_default()
    })
}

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

fn text_str(value: &str) -> String {
    let stripped: String = value
        .chars()
        .filter(|c| !matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}'))
        .collect();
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

fn lower_invariant(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        push_lower_invariant(c, &mut out);
    }
    out
}

fn upper_invariant(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        // Invariant simple uppercase: ß and dotless ı are unchanged. Rust expands both.
        if matches!(c, '\u{00DF}' | '\u{0131}') {
            out.push(c);
            continue;
        }
        let mut chars = c.to_uppercase();
        match chars.next() {
            None => out.push(c),
            Some(first) => {
                out.push(first);
                for extra in chars {
                    out.push(extra);
                }
            }
        }
    }
    out
}

fn latin_digit(c: char) -> char {
    let unit = u32::from(c);
    let base = if (0x0660..=0x0669).contains(&unit) {
        0x0660
    } else if (0x06F0..=0x06F9).contains(&unit) {
        0x06F0
    } else {
        return c;
    };
    match u8::try_from(unit - base) {
        Ok(offset) => char::from(b'0' + offset),
        Err(_) => c,
    }
}

fn to_latin_digits(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    let text = text_str(raw);
    if text.is_empty() {
        return String::new();
    }
    text.chars().map(latin_digit).collect()
}

fn is_js_ws(code: u32) -> bool {
    matches!(
        code,
        0x9 | 0xA
            | 0xB
            | 0xC
            | 0xD
            | 0x20
            | 0xA0
            | 0x1680
            | 0x2028
            | 0x2029
            | 0x202F
            | 0x205F
            | 0x3000
            | 0xFEFF
    ) || (0x2000..=0x200A).contains(&code)
}

fn collapse_js(value: &str) -> String {
    let mut out = String::new();
    let mut pending = false;
    let mut has = false;
    for ch in value.chars() {
        if is_js_ws(u32::from(ch)) {
            if has {
                pending = true;
            }
            continue;
        }
        if pending {
            out.push(' ');
            pending = false;
        }
        out.push(ch);
        has = true;
    }
    out
}

/// `LookupNormalizer.Normalize`.
fn lookup_normalize(value: &str) -> String {
    if value.is_empty() {
        return String::new();
    }
    let lowered = lower_invariant(value);
    let mut kept = String::new();
    for ch in lowered.chars() {
        let code = u32::from(ch);
        if (0x0610..=0x061A).contains(&code)
            || (0x064B..=0x065F).contains(&code)
            || code == 0x0670
            || code == 0x0640
        {
            continue;
        }
        let mapped = if matches!(code, 0x0622 | 0x0623 | 0x0625 | 0x0671) {
            0x0627
        } else if code == 0x0629 {
            0x0647
        } else if code == 0x0649 {
            0x064A
        } else if (0x0660..=0x0669).contains(&code) {
            u32::from('0') + (code - 0x0660)
        } else {
            code
        };
        let Some(mapped_char) = char::from_u32(mapped) else {
            kept.push(' ');
            continue;
        };
        if (0x0600..=0x06FF).contains(&mapped)
            || mapped_char.is_ascii_lowercase()
            || mapped_char.is_ascii_digit()
            || is_js_ws(mapped)
        {
            kept.push(mapped_char);
        } else {
            kept.push(' ');
        }
    }
    collapse_js(&kept)
}

fn label_index() -> &'static HashMap<String, String> {
    static INDEX: OnceLock<HashMap<String, String>> = OnceLock::new();
    INDEX.get_or_init(|| {
        let mut index = HashMap::new();
        for (code, label) in catalog() {
            index.insert(lookup_normalize(label), code.clone());
        }
        index
    })
}

fn resolve_code(subject_name: &str) -> Option<String> {
    if subject_name.chars().all(is_dotnet_ws) {
        return None;
    }
    let trimmed = subject_name.trim();
    let upper = upper_invariant(trimmed);
    if catalog().contains_key(&upper) {
        return Some(upper);
    }
    label_index().get(&lookup_normalize(subject_name)).cloned()
}

fn normalize_k5(raw: Option<&str>) -> String {
    let mut text = to_latin_digits(raw).trim().to_string();
    text = text.trim_matches('#').trim().to_string();
    if text.is_empty() {
        return String::new();
    }
    if text.bytes().all(|b| b.is_ascii_digit()) && text.chars().count() < 4 {
        format!("{text:0>4}")
    } else {
        text
    }
}

fn k5_codes() -> Result<&'static HashMap<String, String>, String> {
    static CODES: OnceLock<HashMap<String, String>> = OnceLock::new();
    if let Some(codes) = CODES.get() {
        return Ok(codes);
    }
    let parsed = serde_json::from_str::<HashMap<String, String>>(&utf16_le(include_bytes!(
        "../data/massar-subject-codes.utf16"
    )))
    .map_err(|err| {
        format!(
            "System.InvalidOperationException: Embedded resource massar-subject-codes.json is empty: {err}"
        )
    })?;
    Ok(CODES.get_or_init(|| parsed))
}

/// Port of `ResolveK5` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSubjectResolver.cs:57`).
pub fn resolve_k5(massar_subject_code: Option<String>) -> Result<Option<String>, String> {
    let key = normalize_k5(massar_subject_code.as_deref());
    if key.is_empty() {
        return Ok(None);
    }
    Ok(k5_codes()?.get(&key).cloned())
}

/// Port of `ResolveLabel` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSubjectResolver.cs:67`).
pub fn resolve_label(subject_label: Option<String>) -> Result<Option<String>, String> {
    let Some(raw) = subject_label else {
        return Ok(None);
    };
    let text = text_str(&raw);
    if text.is_empty() {
        return Ok(None);
    }
    let joined = text.replace(" و ", " و");
    Ok(resolve_code(&joined).or_else(|| resolve_code(&text)))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn k5_hashes_arabic_digits_and_short_numbers() {
        assert_eq!(
            resolve_k5(Some("#0019#".to_string())).unwrap().as_deref(),
            Some("MATH")
        );
        assert_eq!(
            resolve_k5(Some("19".to_string())).unwrap().as_deref(),
            Some("MATH")
        );
        assert_eq!(
            resolve_k5(Some("١٩".to_string())).unwrap().as_deref(),
            Some("MATH")
        );
        assert_eq!(
            resolve_k5(Some("0018".to_string())).unwrap().as_deref(),
            Some("SOCIAL_STUDIES")
        );
        assert!(resolve_k5(Some("0001".to_string())).unwrap().is_none());
    }

    #[test]
    fn waw_is_joined_before_the_catalog_lookup() {
        assert_eq!(
            resolve_label(Some("الاقتصاد العام و الإحصاء".to_string()))
                .unwrap()
                .as_deref(),
            Some("ECONOMICS_STATS")
        );
        assert_eq!(
            resolve_label(Some("الرياضيات".to_string()))
                .unwrap()
                .as_deref(),
            Some("MATH")
        );
    }
}
