//! The Rust port of `src/Pencil2.Application/Staff/SectionNameNormalizer.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::is_unicode_decimal_digit;

fn strip_group_suffix(trimmed: &str) -> &str {
    // Matches Regex `(?::|\s+)[Gg]\d+$`
    let mut idx = trimmed.len();
    let mut saw_digit = false;
    for ch in trimmed.chars().rev() {
        if is_unicode_decimal_digit(ch) {
            saw_digit = true;
            idx -= ch.len_utf8();
        } else {
            break;
        }
    }
    if !saw_digit {
        return trimmed;
    }

    let Some(g_char) = trimmed[..idx].chars().next_back() else {
        return trimmed;
    };
    if g_char != 'g' && g_char != 'G' {
        return trimmed;
    }
    idx -= g_char.len_utf8();

    let Some(before_g) = trimmed[..idx].chars().next_back() else {
        return trimmed;
    };
    if before_g == ':' {
        return trimmed[..idx - before_g.len_utf8()].trim();
    }
    if before_g.is_whitespace() {
        while let Some(ws) = trimmed[..idx].chars().next_back() {
            if ws.is_whitespace() {
                idx -= ws.len_utf8();
            } else {
                break;
            }
        }
        return trimmed[..idx].trim();
    }

    trimmed
}

/// Port of `Normalize` (`src/Pencil2.Application/Staff/SectionNameNormalizer.cs:15`).
pub fn normalize(section: Option<String>) -> Result<String, String> {
    let Some(raw) = section else {
        return Ok(String::new());
    };
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(String::new());
    }
    Ok(strip_group_suffix(trimmed).to_string())
}
