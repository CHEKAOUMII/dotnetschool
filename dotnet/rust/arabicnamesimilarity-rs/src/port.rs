//! Port of `ArabicNameSimilarity`: phonetic and token-set scores in `[0.0, 1.0]`.
//!
//! String indexes follow .NET UTF-16 code units. `char.ToLowerInvariant` is the
//! invariant simple map (no Turkish I and no final-sigma rule).

#![forbid(unsafe_code)]

use unicode_general_category::{GeneralCategory, get_general_category};
use unicode_normalization::UnicodeNormalization;

const NRE: &str =
    "System.NullReferenceException: Object reference not set to an instance of an object.";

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

fn blank(value: Option<&str>) -> bool {
    value.is_none_or(|text| text.chars().all(is_dotnet_ws))
}

fn text_str(value: &str) -> String {
    let stripped: String = value
        .chars()
        .filter(|c| !matches!(c, '\u{200E}' | '\u{200F}' | '\u{202A}'..='\u{202E}'))
        .collect();
    let mut out = String::with_capacity(stripped.len());
    let mut in_run = false;
    for c in stripped.chars() {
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
    trim_ws(&out)
}

fn trim_ws(value: &str) -> String {
    let chars: Vec<char> = value.chars().collect();
    let start = chars
        .iter()
        .position(|c| !is_dotnet_ws(*c))
        .unwrap_or(chars.len());
    let end = chars
        .iter()
        .rposition(|c| !is_dotnet_ws(*c))
        .map_or(start, |i| i + 1);
    chars[start..end].iter().collect()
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

fn to_latin_digits(value: &str) -> String {
    let text = text_str(value);
    if text.is_empty() {
        return String::new();
    }
    text.chars().map(latin_digit).collect()
}

/// Invariant simple lowercase. A mapping Rust expands stays unchanged, matching
/// `char.ToLowerInvariant` on this runtime (İ does not become `i` + dot).
fn lower_invariant(c: char) -> char {
    if c == '\u{0130}' {
        return c;
    }
    let mut chars = c.to_lowercase();
    let Some(first) = chars.next() else {
        return c;
    };
    if chars.next().is_some() { c } else { first }
}

fn unify(c: char) -> char {
    match c {
        '\u{0622}' | '\u{0623}' | '\u{0625}' | '\u{0671}' => '\u{0627}',
        '\u{0624}' => '\u{0648}',
        '\u{0626}' | '\u{0649}' => '\u{064A}',
        '\u{0629}' => '\u{0647}',
        other => other,
    }
}

fn normalize_text(value: &str) -> String {
    let latin = to_latin_digits(value);
    if latin.is_empty() {
        return String::new();
    }
    let mut sb = String::new();
    for ch in latin.nfd() {
        if get_general_category(ch) == GeneralCategory::NonspacingMark || ch == '\u{0640}' {
            continue;
        }
        let lower = lower_invariant(unify(ch));
        if ('\u{0600}'..='\u{06FF}').contains(&lower) || lower.is_ascii_lowercase() {
            sb.push(lower);
        } else {
            sb.push(' ');
        }
    }
    let mut processed = Vec::new();
    for token in sb.split(' ').filter(|token| !token.is_empty()) {
        let token = if utf16_len(token) > 2 && token.starts_with("ال") {
            token.chars().skip(2).collect::<String>()
        } else {
            token.to_string()
        };
        if !token.is_empty() {
            processed.push(token);
        }
    }
    processed.join(" ")
}

fn utf16_len(value: &str) -> usize {
    value.encode_utf16().count()
}

fn units(value: &str) -> Vec<u16> {
    value.encode_utf16().collect()
}

fn jaro_winkler_units(s1: &[u16], s2: &[u16]) -> f64 {
    if s1 == s2 {
        return 1.0;
    }
    if s1.is_empty() || s2.is_empty() {
        return 0.0;
    }
    let mut max_dist = (s1.len().max(s2.len()) / 2) as isize - 1;
    if max_dist < 0 {
        max_dist = 0;
    }
    let max_dist = max_dist as usize;
    let mut matched1 = vec![false; s1.len()];
    let mut matched2 = vec![false; s2.len()];
    let mut matches = 0usize;
    for i in 0..s1.len() {
        let start = i.saturating_sub(max_dist);
        let end = (i + max_dist + 1).min(s2.len());
        for j in start..end {
            if matched2[j] || s1[i] != s2[j] {
                continue;
            }
            matched1[i] = true;
            matched2[j] = true;
            matches += 1;
            break;
        }
    }
    if matches == 0 {
        return 0.0;
    }
    let mut transpositions = 0usize;
    let mut k = 0usize;
    for i in 0..s1.len() {
        if !matched1[i] {
            continue;
        }
        while k < s2.len() && !matched2[k] {
            k += 1;
        }
        // INFALLIBLE: every match in s1 has a partner in s2.
        if k >= s2.len() {
            return 0.0;
        }
        if s1[i] != s2[k] {
            transpositions += 1;
        }
        k += 1;
    }
    let matches_f = matches as f64;
    let jaro = ((matches_f / s1.len() as f64)
        + (matches_f / s2.len() as f64)
        + ((matches_f - (transpositions as f64 / 2.0)) / matches_f))
        / 3.0;
    let max_prefix = 4.min(s1.len()).min(s2.len());
    let mut prefix = 0usize;
    for i in 0..max_prefix {
        if s1[i] == s2[i] {
            prefix += 1;
        } else {
            break;
        }
    }
    let jaro_winkler = jaro + (prefix as f64 * 0.1 * (1.0 - jaro));
    jaro_winkler.clamp(0.0, 1.0)
}

fn jaro_winkler_str(s1: &str, s2: &str) -> f64 {
    jaro_winkler_units(&units(s1), &units(s2))
}

fn token_set(norm_a: &str, norm_b: &str) -> f64 {
    let mut tokens_a: Vec<&str> = norm_a
        .split(' ')
        .filter(|token| !token.is_empty())
        .collect();
    let mut tokens_b: Vec<&str> = norm_b
        .split(' ')
        .filter(|token| !token.is_empty())
        .collect();
    if tokens_a.is_empty() || tokens_b.is_empty() {
        return 0.0;
    }
    tokens_a.sort_unstable();
    tokens_b.sort_unstable();
    let sorted_a = tokens_a.join(" ");
    let sorted_b = tokens_b.join(" ");
    if sorted_a == sorted_b {
        1.0
    } else {
        jaro_winkler_str(&sorted_a, &sorted_b)
    }
}

fn score_pair(a: Option<&str>, b: Option<&str>) -> f64 {
    if blank(a) && blank(b) {
        return 1.0;
    }
    if blank(a) || blank(b) {
        return 0.0;
    }
    // Both sides are non-blank, so each string is present.
    let (Some(a), Some(b)) = (a, b) else {
        return 0.0;
    };
    let norm_a = normalize_text(a);
    let norm_b = normalize_text(b);
    if norm_a.is_empty() && norm_b.is_empty() {
        return 1.0;
    }
    if norm_a.is_empty() || norm_b.is_empty() {
        return 0.0;
    }
    if norm_a == norm_b {
        return 1.0;
    }
    let full = jaro_winkler_str(&norm_a, &norm_b);
    let tokens = token_set(&norm_a, &norm_b);
    if full >= tokens { full } else { tokens }
}

/// Port of `Score`.
pub fn score(a: Option<String>, b: Option<String>) -> Result<f64, String> {
    Ok(score_pair(a.as_deref(), b.as_deref()))
}

/// Port of `Compute`.
pub fn compute(a: Option<String>, b: Option<String>) -> Result<f64, String> {
    Ok(score_pair(a.as_deref(), b.as_deref()))
}

/// Port of `Normalize`.
pub fn normalize(value: Option<String>) -> Result<String, String> {
    if blank(value.as_deref()) {
        return Ok(String::new());
    }
    let Some(value) = value.as_deref() else {
        return Ok(String::new());
    };
    Ok(normalize_text(value))
}

/// Port of `JaroWinkler`.
///
/// `string.Equals(null, null)` is true and returns `1`. A null left side throws.
/// An empty left side returns `0` before the right side is read, so a null right
/// side is not touched.
pub fn jaro_winkler(s1: Option<String>, s2: Option<String>) -> Result<f64, String> {
    match (s1.as_deref(), s2.as_deref()) {
        (None, None) => Ok(1.0),
        (None, _) => Err(NRE.to_string()),
        (Some(""), None) => Ok(0.0),
        (Some(_), None) => Err(NRE.to_string()),
        (Some(left), Some(right)) => Ok(jaro_winkler_str(left, right)),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn swapped_arabic_names_and_article_are_identical() {
        let swapped = compute(
            Some("دمسيري أحمد".to_string()),
            Some("أحمد دمسيري".to_string()),
        )
        .unwrap();
        assert_eq!(swapped, 1.0);
        let article = score(
            Some("الأستاذ محمد".to_string()),
            Some("محمد الاستاذ".to_string()),
        )
        .unwrap();
        assert_eq!(article, 1.0);
        assert_eq!(
            normalize(Some("فاطمة".to_string())).unwrap(),
            normalize(Some("فاطمه".to_string())).unwrap()
        );
        assert_eq!(
            normalize(Some("على".to_string())).unwrap(),
            normalize(Some("علي".to_string())).unwrap()
        );
    }

    #[test]
    fn blanks_accents_and_jaro_edges() {
        assert_eq!(score(None, None).unwrap(), 1.0);
        assert_eq!(score(Some("محمد".to_string()), None).unwrap(), 0.0);
        assert_eq!(normalize(Some("Élève".to_string())).unwrap(), "eleve");
        assert_eq!(
            jaro_winkler(Some(String::new()), Some(String::new())).unwrap(),
            1.0
        );
        assert_eq!(jaro_winkler(None, None).unwrap(), 1.0);
        assert_eq!(jaro_winkler(Some(String::new()), None).unwrap(), 0.0);
        assert!(jaro_winkler(None, Some("أحمد".to_string())).is_err());
    }
}
