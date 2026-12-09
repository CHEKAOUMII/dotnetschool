//! The Rust port of `src/Pencil2.Application/Teachers/PprNormalizer.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{to_latin_digits, to_upper_invariant};

/// Port of `NormalizeOptional` (`src/Pencil2.Application/Teachers/PprNormalizer.cs:12`).
pub fn normalize_optional(raw: Option<String>) -> Result<Option<String>, String> {
    // INFALLIBLE: pure string normalization.
    let Some(r) = raw.filter(|s| !s.trim().is_empty()) else {
        return Ok(None);
    };
    let normalized = to_latin_digits(Some(&r));
    let trimmed = normalized.trim();
    if trimmed.is_empty() {
        Ok(None)
    } else {
        Ok(Some(to_upper_invariant(trimmed)))
    }
}

/// Port of `Normalize` (`src/Pencil2.Application/Teachers/PprNormalizer.cs:23`).
pub fn normalize(raw: Option<String>) -> Result<String, String> {
    // INFALLIBLE: delegates to normalize_optional.
    Ok(normalize_optional(raw)?.unwrap_or_default())
}
