//! Port of `FetCycleClassifier.Classify`.
//! Massar year wins, then the group, then the year label. Primary groups are dropped.

#![forbid(unsafe_code)]

use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const COLLEGIAL: &str = "secondary_collegial"; // recorded-literal: CycleCodes.Collegial
const QUALIFIANT: &str = "secondary_qualifiant"; // recorded-literal: CycleCodes.Qualifiant
const PRIMARY: &str = "primary"; // recorded-literal: CycleCodes.Primary

fn ws(c: char) -> bool {
    matches!(
        get_general_category(c),
        GeneralCategory::SpaceSeparator | GeneralCategory::LineSeparator | GeneralCategory::ParagraphSeparator
    ) || matches!(c, '\t' | '\n' | '\u{000B}' | '\u{000C}' | '\r' | '\u{0085}')
}

fn trim(value: &str) -> String {
    let chars: Vec<char> = value.chars().collect();
    let start = chars.iter().position(|c| !ws(*c)).unwrap_or(chars.len());
    let end = chars.iter().rposition(|c| !ws(*c)).map_or(start, |i| i + 1);
    chars[start..end].iter().collect()
}

fn text(value: &str) -> String {
    let mut out = String::new();
    let mut run = false;
    for c in value.chars() {
        if matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}') {
            continue;
        }
        if ws(c) {
            if !run {
                out.push(' ');
                run = true;
            }
        } else {
            run = false;
            out.push(c);
        }
    }
    trim(&out)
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

fn latin(value: Option<&str>) -> String {
    value.map(|raw| text(raw).chars().map(latin_digit).collect()).unwrap_or_default()
}

fn upper(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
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

fn push_lower(c: char, out: &mut String) {
    if c == '\u{0130}' {
        out.push(c);
        return;
    }
    let mut chars = c.to_lowercase();
    let Some(first) = chars.next() else {
        out.push(c);
        return;
    };
    if chars.next().is_some() { out.push(c) } else { out.push(first) }
}

fn fold(c: char) -> char {
    match c {
        '\u{0623}' | '\u{0625}' | '\u{0622}' | '\u{0671}' => '\u{0627}',
        '\u{0624}' => '\u{0648}',
        '\u{0626}' | '\u{0649}' => '\u{064A}',
        '\u{0629}' => '\u{0647}',
        other => other,
    }
}

fn key(value: &str) -> String {
    let text = text(value);
    if text.is_empty() {
        return String::new();
    }
    let mut folded = String::new();
    for c in text.nfd() {
        if get_general_category(c) == GeneralCategory::NonspacingMark || ('\u{064B}'..='\u{065F}').contains(&c) || c == '\u{0670}' || c == '\u{0640}' {
            continue;
        }
        folded.push(fold(c));
    }
    let mut lower = String::new();
    for c in folded.chars() {
        push_lower(c, &mut lower);
    }
    lower
        .chars()
        .filter(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || ('\u{0600}'..='\u{06FF}').contains(c))
        .collect()
}

fn detect(label: Option<&str>) -> Option<&'static str> {
    let label = label?;
    if label.chars().all(ws) {
        return None;
    }
    let k = key(label);
    if k.contains("اعدادي") || k.contains("apic") || k.contains("1ac") || k.contains("2ac") || k.contains("3ac") {
        Some(COLLEGIAL)
    } else if k.contains("تاهيلي") || k.contains("باكالوريا") || k.contains("bac") || k.contains("جذع") || k.contains("tc") {
        Some(QUALIFIANT)
    } else if k.contains("ابتدائي") || k.contains("ابتدايي") || k.contains("primary") {
        Some(PRIMARY)
    } else {
        None
    }
}

fn massar(year: Option<&str>) -> Option<&'static str> {
    let y = upper(&latin(year));
    let c: Vec<char> = y.chars().collect();
    let ok = c.len() == 10 && (c[0] == '2' || c[0] == '3') && c[1] == 'A' && c[2..].iter().all(|x| x.is_ascii_digit());
    if ok { Some(if c[0] == '2' { COLLEGIAL } else { QUALIFIANT }) } else { None }
}

fn strip(group: &str) -> &str {
    let bytes = group.as_bytes();
    let mut i = bytes.len();
    while i > 0 && bytes[i - 1].is_ascii_digit() {
        i -= 1;
    }
    if i < 2 || i == bytes.len() || bytes[i - 1] != b'G' || bytes[i - 2] != b':' {
        return group;
    }
    &group[..i - 2]
}

fn place(value: &str) -> String {
    if value.is_empty() {
        return String::new();
    }
    let mut folded = String::new();
    for c in trim(value).chars() {
        if ('\u{2010}'..='\u{2015}').contains(&c) {
            folded.push('-');
        } else if !ws(c) && c != '_' {
            folded.push(c);
        }
    }
    upper(&folded)
}

fn level(value: &str, prefix: &str) -> bool {
    value == prefix || value.starts_with(&format!("{prefix}-"))
}

fn infer(section: &str) -> Option<&'static str> {
    let value = place(section);
    if value.is_empty() {
        return None;
    }
    if ["1APIC", "2APIC", "3APIC"].iter().any(|p| level(&value, p)) {
        return Some(COLLEGIAL);
    }
    if ["1AP", "2AP", "3AP", "4AP", "5AP", "6AP"].iter().any(|p| level(&value, p)) {
        return Some(PRIMARY);
    }
    if ["1BAC", "2BAC", "3BAC", "TCS", "TCL"].iter().any(|p| value.starts_with(p)) {
        return Some(QUALIFIANT);
    }
    None
}

fn group_cycle(name: Option<&str>) -> Option<&'static str> {
    let upper = upper(&latin(name));
    let group = strip(upper.trim()).to_string();
    if let Some(known @ (QUALIFIANT | COLLEGIAL)) = infer(&group) {
        return Some(known);
    }
    if group.starts_with("TC") {
        return Some(QUALIFIANT);
    }
    if group.starts_with("1AC") || group.starts_with("2AC") || group.starts_with("3AC") || group.contains("ASCG") {
        return Some(COLLEGIAL);
    }
    None
}

/// Port of `Classify`.
pub fn classify(year_name: Option<String>, group_name: Option<String>) -> Result<Option<String>, String> {
    let cycle = massar(year_name.as_deref())
        .or_else(|| group_cycle(group_name.as_deref()))
        .or_else(|| detect(year_name.as_deref()));
    Ok(cycle.map(str::to_string))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn massar_wins_and_primary_group_is_dropped() {
        let c = |y: Option<&str>, g: Option<&str>| classify(y.map(str::to_string), g.map(str::to_string)).unwrap();
        assert_eq!(c(Some("2A31101110"), Some("2BAC-PC1")).as_deref(), Some(COLLEGIAL));
        assert_eq!(c(Some("3A31101110"), Some("1APIC-1")).as_deref(), Some(QUALIFIANT));
        assert_eq!(c(None, Some("3APIC-1")).as_deref(), Some(COLLEGIAL));
        assert_eq!(c(None, Some("TC-S1")).as_deref(), Some(QUALIFIANT));
        assert_eq!(c(None, Some("6AP-2")), None);
        assert_eq!(c(None, Some("1APIC:G2")).as_deref(), Some(COLLEGIAL));
    }
}
