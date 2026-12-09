//! The Rust port of `NotesCcCycle`, recorded through `NotesCcCycleExports`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};
use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const COLLEGIAL: &str = "secondary_collegial";
const QUALIFIANT: &str = "secondary_qualifiant";
const PRIMARY: &str = "primary";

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

fn normalize_key(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    if raw.chars().all(is_dotnet_ws) {
        return String::new();
    }
    let text = text_str(raw);
    if text.is_empty() {
        return String::new();
    }
    let mut folded = String::new();
    for c in text.nfd() {
        if get_general_category(c) == GeneralCategory::NonspacingMark
            || ('\u{064B}'..='\u{065F}').contains(&c)
            || c == '\u{0670}'
            || c == '\u{0640}'
        {
            continue;
        }
        folded.push(fold_letter(c));
    }
    let mut lower = String::new();
    for c in folded.chars() {
        push_lower_invariant(c, &mut lower);
    }
    lower
        .chars()
        .filter(|c| {
            c.is_ascii_lowercase() || c.is_ascii_digit() || ('\u{0600}'..='\u{06FF}').contains(c)
        })
        .collect()
}

fn detect_cycle(level_label: Option<&str>) -> Option<&'static str> {
    if level_label.is_none_or(|text| text.chars().all(is_dotnet_ws)) {
        return None;
    }
    let key = normalize_key(level_label);
    if key.contains("اعدادي")
        || key.contains("apic")
        || key.contains("1ac")
        || key.contains("2ac")
        || key.contains("3ac")
    {
        Some(COLLEGIAL)
    } else if key.contains("تاهيلي")
        || key.contains("باكالوريا")
        || key.contains("bac")
        || key.contains("جذع")
        || key.contains("tc")
    {
        Some(QUALIFIANT)
    } else if key.contains("ابتدائي") || key.contains("ابتدايي") || key.contains("primary")
    {
        Some(PRIMARY)
    } else {
        None
    }
}

fn normalized_code(level_code: Option<&str>) -> String {
    upper_invariant(to_latin_digits(level_code).trim())
}

/// First two UTF-16 code units, matching `string[..2]`. A split surrogate is `{"$utf16":[...]}`.
fn prefix_value(code: &str) -> Value {
    let units: Vec<u16> = code.encode_utf16().collect();
    if units.len() < 2 {
        return Value::String(String::new());
    }
    let taken = &units[..2];
    match String::from_utf16(taken) {
        Ok(text) => Value::String(text),
        Err(_) => json!({ "$utf16": taken.to_vec() }),
    }
}

fn cycle_of(prefix: &Value) -> Option<&'static str> {
    match prefix.as_str() {
        Some("2A") => Some(COLLEGIAL),
        Some("3A") => Some(QUALIFIANT),
        _ => None,
    }
}

/// Port of `Resolve` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcCycleExports.cs:8`).
pub fn resolve(
    level_code: Option<String>,
    level_label: Option<String>,
) -> Result<serde_json::Value, String> {
    let code = normalized_code(level_code.as_deref());
    let prefix = prefix_value(&code);
    let cycle = cycle_of(&prefix);
    let label_cycle = detect_cycle(level_label.as_deref());
    let mismatch = match (cycle, label_cycle) {
        (Some(left), Some(right)) => !left.eq_ignore_ascii_case(right),
        _ => false,
    };
    Ok(json!({
        "CycleCode": cycle,
        "Prefix": prefix,
        "LabelCycleCode": label_cycle,
        "LabelMismatch": mismatch,
        "IsKnown": cycle.is_some(),
    }))
}

/// Port of `IsKnownPrefix` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcCycleExports.cs:11`).
pub fn is_known_prefix(level_code: Option<String>) -> Result<bool, String> {
    let prefix = prefix_value(&normalized_code(level_code.as_deref()));
    Ok(matches!(prefix.as_str(), Some("2A") | Some("3A")))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn o5_prefix_wins_and_d9_only_warns() {
        let collegial = resolve(Some("2A1".to_string()), Some("الأولى إعدادي".to_string())).unwrap();
        assert_eq!(collegial["CycleCode"], "secondary_collegial");
        assert_eq!(collegial["LabelMismatch"], false);
        let mismatch = resolve(
            Some("2A1".to_string()),
            Some("الثانوي التأهيلي".to_string()),
        )
        .unwrap();
        assert_eq!(mismatch["CycleCode"], "secondary_collegial");
        assert_eq!(mismatch["LabelMismatch"], true);
        let primary = resolve(Some("1AP".to_string()), Some("الأولى ابتدائي".to_string())).unwrap();
        assert!(primary["CycleCode"].is_null());
        assert_eq!(primary["LabelMismatch"], false);
        assert!(!is_known_prefix(Some("1AP".to_string())).unwrap());
        assert!(is_known_prefix(Some("3a".to_string())).unwrap());
    }
}
