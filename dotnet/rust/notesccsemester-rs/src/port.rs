//! The Rust port of `NotesCcSemester.Resolve`, recorded through `NotesCcSemesterExports`.

#![forbid(unsafe_code)]

use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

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

/// Port of `Resolve` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcSemesterExports.cs:6`).
pub fn resolve(session_label: Option<String>) -> Result<Option<String>, String> {
    let key = normalize_key(session_label.as_deref());
    if key.contains("الاولي") || key.contains("الاولى") {
        Ok(Some("1".to_string()))
    } else if key.contains("الثانيه") || key.contains("الثانية") {
        Ok(Some("2".to_string()))
    } else {
        Ok(None)
    }
}

#[cfg(test)]
mod tests {
    use super::resolve;

    #[test]
    fn moroccan_semester_labels() {
        assert_eq!(
            resolve(Some("الدورة الأولى".to_string()))
                .unwrap()
                .as_deref(),
            Some("1")
        );
        assert_eq!(
            resolve(Some("الدورة الثانية".to_string()))
                .unwrap()
                .as_deref(),
            Some("2")
        );
        assert_eq!(
            resolve(Some("الدورة الثانيه".to_string()))
                .unwrap()
                .as_deref(),
            Some("2")
        );
        assert!(resolve(Some("الدورة 1".to_string())).unwrap().is_none());
        assert_eq!(
            resolve(Some("الدورة الأولى والثانية".to_string()))
                .unwrap()
                .as_deref(),
            Some("1")
        );
    }
}
