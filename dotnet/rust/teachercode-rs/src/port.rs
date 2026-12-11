//! The Rust port of `src/Pencil2.Application/Teachers/TeacherCode.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::to_latin_digits;

/// Port of `TryNormalizeCin` (`src/Pencil2.Application/Teachers/TeacherCode.cs:18`).
pub fn try_normalize_cin(raw_cin: Option<String>) -> Result<Option<String>, String> {
    // INFALLIBLE: pure CIN normalization and regex-equivalent scan.
    let compact: String = to_latin_digits(raw_cin.as_deref())
        .chars()
        .filter(|ch| !ch.is_whitespace())
        .collect();
    let prefix_len = compact
        .bytes()
        .take_while(|b| b.is_ascii_alphabetic())
        .count();
    if prefix_len == 0 {
        return Ok(None);
    }
    let rest = &compact[prefix_len..];
    if rest.is_empty() || !rest.bytes().all(|b| b.is_ascii_digit()) {
        return Ok(None);
    }
    let prefix = compact[..prefix_len].to_ascii_uppercase();
    let trimmed_num = rest.trim_start_matches('0');
    let number = if trimmed_num.is_empty() {
        "0"
    } else {
        trimmed_num
    };
    Ok(Some(format!("{prefix}|{number}")))
}
