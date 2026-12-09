//! Port of `FetSectionNames.ExtractBaseClassName`.
//! A trailing `:G2` / ` G2` is a subgroup. Any other colon tail stays.

#![forbid(unsafe_code)]

use unicode_general_category::{GeneralCategory, get_general_category};

fn ws(c: char) -> bool {
    matches!(
        get_general_category(c),
        GeneralCategory::SpaceSeparator
            | GeneralCategory::LineSeparator
            | GeneralCategory::ParagraphSeparator
    ) || matches!(c, '\t' | '\n' | '\u{000B}' | '\u{000C}' | '\r' | '\u{0085}')
}

fn digit(c: char) -> bool {
    u32::from(c) <= 0xFFFF && get_general_category(c) == GeneralCategory::DecimalNumber
}

fn trim(chars: &[char]) -> String {
    let start = chars.iter().position(|c| !ws(*c)).unwrap_or(chars.len());
    let end = chars.iter().rposition(|c| !ws(*c)).map_or(start, |i| i + 1);
    chars[start..end].iter().collect()
}

fn suffix(chars: &[char]) -> Option<usize> {
    let mut k = chars.len();
    while k > 0 && digit(chars[k - 1]) {
        k -= 1;
    }
    if k == chars.len() || k == 0 || (chars[k - 1] != 'G' && chars[k - 1] != 'g') {
        return None;
    }
    let g = k - 1;
    if g == 0 {
        return None;
    }
    if chars[g - 1] == ':' {
        return Some(g - 1);
    }
    if !ws(chars[g - 1]) {
        return None;
    }
    let mut i = g - 1;
    while i > 0 && ws(chars[i - 1]) {
        i -= 1;
    }
    Some(i)
}

fn colon(chars: &[char]) -> Option<String> {
    let at = chars.iter().rposition(|c| *c == ':')?;
    if at == 0 || at + 1 >= chars.len() {
        return None;
    }
    let group = trim(&chars[at + 1..]);
    (group.starts_with('G') || group.starts_with('g')).then(|| trim(&chars[..at]))
}

/// Port of `ExtractBaseClassName`.
pub fn extract_base_class_name(label: Option<String>) -> Result<String, String> {
    let Some(raw) = label else {
        return Ok(String::new());
    };
    if raw.chars().all(ws) {
        return Ok(String::new());
    }
    let chars: Vec<char> = trim(&raw.chars().collect::<Vec<_>>()).chars().collect();
    if let Some(index) = suffix(&chars) {
        return Ok(trim(&chars[..index]));
    }
    if let Some(name) = colon(&chars) {
        return Ok(name);
    }
    Ok(chars.into_iter().collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn subgroup_drops_and_arabic_tail_stays() {
        let base = |s: &str| extract_base_class_name(Some(s.to_string())).unwrap();
        assert_eq!(base("2/1:G2"), "2/1");
        assert_eq!(base("2/1:المعهد"), "2/1:المعهد");
        assert_eq!(base("TCSF-1:G1 + TCSF-2:G2"), "TCSF-1:G1 + TCSF-2");
        assert_eq!(base("1APIC-1:G١٢"), "1APIC-1");
        assert_eq!(extract_base_class_name(None).unwrap(), "");
    }
}
