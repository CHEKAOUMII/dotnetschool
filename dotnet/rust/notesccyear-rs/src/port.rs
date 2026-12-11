//! The Rust port of `NotesCcYear`, recorded through `NotesCcYearExports`.

#![forbid(unsafe_code)]

use std::sync::OnceLock;

use regex::Regex;
use serde_json::json;
use unicode_general_category::{GeneralCategory, get_general_category};

const OFFSET: i64 = 2007;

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

fn year_regex() -> Option<&'static Regex> {
    static RE: OnceLock<Option<Regex>> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"\b(20\d{2})\s*[/\-_]\s*(20\d{2})\b").ok())
        .as_ref()
}

fn normalize_school_year(value: Option<&str>) -> Option<String> {
    if value.is_none_or(|text| text.chars().all(is_dotnet_ws)) {
        return None;
    }
    let latin = to_latin_digits(value);
    let caps = year_regex()?.captures(&latin)?;
    let y1 = caps.get(1)?.as_str().parse::<i32>().ok()?;
    let y2 = caps.get(2)?.as_str().parse::<i32>().ok()?;
    if y2 == y1 + 1 {
        Some(format!("{y1}/{y2}"))
    } else {
        None
    }
}

fn parse_id(year_id: Option<&str>) -> Option<i64> {
    let text = to_latin_digits(year_id).trim().to_string();
    if text.is_empty() || !text.bytes().all(|byte| byte.is_ascii_digit()) {
        return None;
    }
    text.parse::<i32>().ok().map(i64::from)
}

/// Port of `Resolve` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcYearExports.cs:6`).
pub fn resolve(
    year_label: Option<String>,
    year_id: Option<String>,
) -> Result<serde_json::Value, String> {
    let school_year = normalize_school_year(year_label.as_deref());
    let start_year = school_year.as_deref().and_then(|year| {
        let head: String = year.chars().take(4).collect();
        if head.len() == 4 && head.bytes().all(|byte| byte.is_ascii_digit()) {
            head.parse::<i32>().ok().map(i64::from)
        } else {
            None
        }
    });
    let id = parse_id(year_id.as_deref());
    let matches = match (start_year, id) {
        (Some(start), Some(parsed)) => Some(parsed == start - OFFSET),
        _ => None,
    };
    Ok(json!({
        "SchoolYear": school_year,
        "StartYear": start_year,
        "YearId": id,
        "YearIdMatches": matches,
    }))
}

/// Port of `ParseYearId` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcYearExports.cs:9`).
pub fn parse_year_id(year_id: Option<String>) -> Result<Option<i64>, String> {
    Ok(parse_id(year_id.as_deref()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn m5_is_start_year_minus_2007() {
        let matched = resolve(Some("2025/2026".to_string()), Some("18".to_string())).unwrap();
        assert_eq!(matched["SchoolYear"], "2025/2026");
        assert_eq!(matched["StartYear"], 2025);
        assert_eq!(matched["YearId"], 18);
        assert_eq!(matched["YearIdMatches"], true);
        let warn = resolve(Some("2026/2027".to_string()), Some("18".to_string())).unwrap();
        assert_eq!(warn["YearIdMatches"], false);
        assert!(resolve(Some("2025/2026".to_string()), None).unwrap()["YearIdMatches"].is_null());
        assert_eq!(parse_year_id(Some("١٨".to_string())).unwrap(), Some(18));
        assert_eq!(parse_year_id(Some("M5".to_string())).unwrap(), None);
        assert_eq!(parse_year_id(Some("-1".to_string())).unwrap(), None);
    }
}
