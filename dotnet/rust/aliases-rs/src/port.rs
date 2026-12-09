//! The Rust port of `src/Pencil2.Application/Aliases/`.

#![forbid(unsafe_code)]

const NORMALIZED_TITLES: [&str; 15] = [
    "الاستاذ",
    "الاستاذه",
    "استاذ",
    "استاذه",
    "م",
    "د",
    "دكتور",
    "دكتوره",
    "mr",
    "mme",
    "mme",
    "mr",
    "pr",
    "pr",
    "m",
];

fn is_js_whitespace(code: u32) -> bool {
    matches!(
        code,
        0x0009 | 0x000A | 0x000B | 0x000C | 0x000D | 0x0020 | 0x00A0 | 0x1680 | 0x2000
            ..=0x200A | 0x2028 | 0x2029 | 0x202F | 0x205F | 0x3000 | 0xFEFF
    )
}

fn collapse_whitespace(value: &str) -> String {
    let mut collapsed = String::with_capacity(value.len());
    let mut pending_space = false;
    let mut has_content = false;

    for ch in value.chars() {
        if is_js_whitespace(ch as u32) {
            if has_content {
                pending_space = true;
            }
            continue;
        }
        if pending_space {
            collapsed.push(' ');
            pending_space = false;
        }
        collapsed.push(ch);
        has_content = true;
    }

    collapsed
}

/// Match .NET `CultureInfo.InvariantCulture` lowercase only for characters that can map into
/// the kept set (`a..=z`, `0..=9`, `0x0600..=0x06FF`, or JS whitespace). InvariantCulture maps
/// `'A'..='Z'` and Kelvin sign `'\u{212A}'` to `'a'..='z'`, and leaves `'İ'` (`'\u{0130}'`) alone.
fn fold_invariant_char(ch: char) -> char {
    match ch {
        'A'..='Z' => (ch as u8 + 32) as char,
        '\u{212A}' => 'k',
        _ => ch,
    }
}

/// Replace `"(^| )" + title + "( |$)"` with `" "` using .NET `Regex` non-Multiline semantics:
/// `$` matches at end-of-string or before a single trailing `'\n'`.
fn strip_single_title(input: &str, title: &str) -> String {
    let bytes = input.as_bytes();
    let title_bytes = title.as_bytes();
    let t_len = title_bytes.len();
    let mut out = String::with_capacity(input.len());
    let mut pos = 0;

    while pos < bytes.len() {
        let prefix_candidates: &[usize] = if pos == 0 {
            if bytes[0] == b' ' { &[0, 1] } else { &[0] }
        } else if bytes[pos] == b' ' {
            &[1]
        } else {
            &[]
        };

        let mut matched_end = None;
        for &prefix_len in prefix_candidates {
            let t_start = pos + prefix_len;
            let t_end = t_start + t_len;
            if t_end <= bytes.len() && &bytes[t_start..t_end] == title_bytes {
                let suffix_len = if t_end == bytes.len() {
                    Some(0)
                } else if bytes[t_end] == b' ' {
                    Some(1)
                } else if &bytes[t_end..] == b"\n" {
                    // .NET Regex `$` without Multiline matches right before a final '\n'.
                    Some(0)
                } else {
                    None
                };

                if let Some(s_len) = suffix_len {
                    matched_end = Some(t_end + s_len);
                    break;
                }
            }
        }

        if let Some(next_pos) = matched_end {
            out.push(' ');
            pos = next_pos;
            continue;
        }

        let ch = input[pos..].chars().next().expect("valid utf8");
        out.push(ch);
        pos += ch.len_utf8();
    }

    out
}

/// Port of `NormalizeName` (`src/Pencil2.Application/Aliases/NameResolver.cs:102`).
pub fn normalize_name(value: Option<String>) -> Result<String, String> {
    let Some(value) = value else {
        return Ok(String::new());
    };
    if value.is_empty() {
        return Ok(String::new());
    }

    let mut kept = String::with_capacity(value.len());
    for raw_ch in value.chars() {
        let ch = fold_invariant_char(raw_ch);
        let code = ch as u32;
        if (0x0610..=0x061A).contains(&code)
            || (0x064B..=0x065F).contains(&code)
            || code == 0x0670
            || code == 0x0640
        {
            continue;
        }

        let mapped = match code {
            0x0622 | 0x0623 | 0x0625 | 0x0671 => '\u{0627}',
            0x0629 => '\u{0647}',
            0x0649 => '\u{064A}',
            0x0660..=0x0669 => char::from(b'0' + (code - 0x0660) as u8),
            _ => ch,
        };

        let m = mapped as u32;
        if (0x0600..=0x06FF).contains(&m)
            || mapped.is_ascii_lowercase()
            || mapped.is_ascii_digit()
            || is_js_whitespace(m)
        {
            kept.push(mapped);
        } else {
            kept.push(' ');
        }
    }

    Ok(collapse_whitespace(&kept))
}

/// Port of `StripTitles` (`src/Pencil2.Application/Aliases/NameResolver.cs:109`).
pub fn strip_titles(normalized: String) -> Result<String, String> {
    let mut result = normalized;
    for title in NORMALIZED_TITLES {
        if title.is_empty() {
            continue;
        }
        result = strip_single_title(&result, title);
    }
    Ok(collapse_whitespace(&result))
}

/// Port of `LevenshteinDistance` (`src/Pencil2.Application/Aliases/NameResolver.cs:127`).
/// Computes edit distance over UTF-16 code units, matching C#'s `string.Length` and indexing.
pub fn levenshtein_distance(a: String, b: String) -> Result<i64, String> {
    let units_a: Vec<u16> = a.encode_utf16().collect();
    let units_b: Vec<u16> = b.encode_utf16().collect();
    Ok(levenshtein_utf16(&units_a, &units_b) as i64)
}

fn levenshtein_utf16(a: &[u16], b: &[u16]) -> usize {
    let len_a = a.len();
    let len_b = b.len();
    if len_a == 0 {
        return len_b;
    }
    if len_b == 0 {
        return len_a;
    }

    let mut prev: Vec<usize> = (0..=len_b).collect();
    let mut curr: Vec<usize> = vec![0; len_b + 1];

    for (i, &ca) in a.iter().enumerate() {
        curr[0] = i + 1;
        for (j, &cb) in b.iter().enumerate() {
            curr[j + 1] = if ca == cb {
                prev[j]
            } else {
                1 + prev[j + 1].min(curr[j]).min(prev[j])
            };
        }
        std::mem::swap(&mut prev, &mut curr);
    }

    prev[len_b]
}

/// Port of `Similarity` (`src/Pencil2.Application/Aliases/NameResolver.cs:156`).
pub fn similarity(a: String, b: String) -> Result<f64, String> {
    let units_a: Vec<u16> = a.encode_utf16().collect();
    let units_b: Vec<u16> = b.encode_utf16().collect();
    if units_a.is_empty() && units_b.is_empty() {
        return Ok(1.0);
    }
    if units_a.is_empty() || units_b.is_empty() {
        return Ok(0.0);
    }

    let distance = levenshtein_utf16(&units_a, &units_b);
    let max_len = units_a.len().max(units_b.len());
    Ok(1.0 - (distance as f64) / (max_len as f64))
}

/// Port of `LatinSkeleton` (`src/Pencil2.Application/Aliases/NameResolver.cs:173`).
pub fn latin_skeleton(normalized: String) -> Result<String, String> {
    let mut skeleton = String::with_capacity(normalized.len());
    for ch in normalized.chars() {
        match ch {
            'ا' => skeleton.push('a'),
            'ب' => skeleton.push('b'),
            'ت' => skeleton.push('t'),
            'ث' => skeleton.push_str("th"),
            'ج' => skeleton.push('j'),
            'ح' => skeleton.push('h'),
            'خ' => skeleton.push_str("kh"),
            'د' => skeleton.push('d'),
            'ذ' => skeleton.push_str("dh"),
            'ر' => skeleton.push('r'),
            'ز' => skeleton.push('z'),
            'س' => skeleton.push('s'),
            'ش' => skeleton.push_str("sh"),
            'ص' => skeleton.push('s'),
            'ض' => skeleton.push('d'),
            'ط' => skeleton.push('t'),
            'ظ' => skeleton.push('z'),
            'ع' => {}
            'غ' => skeleton.push_str("gh"),
            'ف' => skeleton.push('f'),
            'ق' => skeleton.push('q'),
            'ك' => skeleton.push('k'),
            'ل' => skeleton.push('l'),
            'م' => skeleton.push('m'),
            'ن' => skeleton.push('n'),
            'ه' => skeleton.push('h'),
            'و' => skeleton.push('w'),
            'ي' => skeleton.push('y'),
            _ => skeleton.push(ch),
        }
    }

    Ok(collapse_whitespace(&skeleton))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalize_handles_arabic_and_invariant_casing() {
        assert_eq!(normalize_name(None).unwrap(), "");
        assert_eq!(normalize_name(Some(String::new())).unwrap(), "");
        assert_eq!(normalize_name(Some("مُحَمَّد".into())).unwrap(), "محمد");
        assert_eq!(
            normalize_name(Some("  أَحْمَدُ  العَلَـوِي  ".into())).unwrap(),
            "احمد العلوي"
        );
        assert_eq!(normalize_name(Some("فاطمة".into())).unwrap(), "فاطمه");
        assert_eq!(normalize_name(Some("إلى".into())).unwrap(), "الي");
        assert_eq!(normalize_name(Some("İstanbul".into())).unwrap(), "stanbul");
        assert_eq!(normalize_name(Some("Kelvin".into())).unwrap(), "kelvin");
        assert_eq!(
            normalize_name(Some("Mr. Smith".into())).unwrap(),
            "mr smith"
        );
    }

    #[test]
    fn strip_titles_matches_regex_pass_semantics() {
        assert_eq!(strip_titles("الاستاذ احمد".into()).unwrap(), "احمد");
        assert_eq!(strip_titles("mr mr smith".into()).unwrap(), "smith");
        assert_eq!(strip_titles("د د علي".into()).unwrap(), "د علي");
        assert_eq!(strip_titles("mr\n".into()).unwrap(), "");
        assert_eq!(strip_titles("م دكتور محمد".into()).unwrap(), "محمد");
    }

    #[test]
    fn levenshtein_and_similarity_use_utf16_units() {
        assert_eq!(
            levenshtein_distance("kitten".into(), "sitting".into()).unwrap(),
            3
        );
        assert_eq!(levenshtein_distance("😀".into(), "😃".into()).unwrap(), 1);
        assert_eq!(similarity("".into(), "".into()).unwrap(), 1.0);
        assert_eq!(similarity("a".into(), "".into()).unwrap(), 0.0);
        assert_eq!(similarity("😀".into(), "😃".into()).unwrap(), 0.5);
    }

    #[test]
    fn latin_skeleton_maps_arabic_and_collapses_whitespace() {
        assert_eq!(latin_skeleton("محمد العلوي".into()).unwrap(), "mhmd allwy");
        assert_eq!(
            latin_skeleton("فاطمه الزهراء".into()).unwrap(),
            "fatmh alzhraء"
        );
        assert_eq!(latin_skeleton("احمد   خالد".into()).unwrap(), "ahmd khald");
    }
}
