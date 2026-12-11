//! The Rust port of `src/Pencil2.Application/Teachers/TeacherNameKey.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{fold_arabic, to_lower_invariant};

const NORMALIZED_TITLES: &[&str] = &[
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
    "pr",
    "m",
];

fn is_token_char(ch: char) -> bool {
    matches!(ch, 'a'..='z' | '0'..='9' | '\u{0600}'..='\u{06FF}')
}

/// Port of `TokenizeName` (`src/Pencil2.Application/Teachers/TeacherNameKey.cs:40`).
pub fn tokenize_name(name: Option<String>) -> Result<Vec<String>, String> {
    // INFALLIBLE: pure Arabic folding, invariant lowercase, and token splitting.
    let folded = to_lower_invariant(&fold_arabic(name.as_deref()));
    let mut tokens = Vec::new();
    let mut start = None;
    for (idx, ch) in folded.char_indices() {
        if is_token_char(ch) {
            if start.is_none() {
                start = Some(idx);
            }
        } else if let Some(s) = start.take() {
            tokens.push(folded[s..idx].to_string());
        }
    }
    if let Some(s) = start {
        tokens.push(folded[s..].to_string());
    }
    Ok(tokens)
}

/// Port of `IsTitleToken` (`src/Pencil2.Application/Teachers/TeacherNameKey.cs:49`).
pub fn is_title_token(token: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: tokenizes and checks title slice membership.
    let tokens = tokenize_name(token)?;
    Ok(tokens.len() == 1 && NORMALIZED_TITLES.contains(&tokens[0].as_str()))
}

/// Port of `StripTitlePrefix` (`src/Pencil2.Application/Teachers/TeacherNameKey.cs:27`).
pub fn strip_title_prefix(name: Option<String>) -> Result<String, String> {
    // INFALLIBLE: drops leading honorific tokens.
    let tokens = tokenize_name(name)?;
    let first = tokens
        .iter()
        .position(|t| !NORMALIZED_TITLES.contains(&t.as_str()))
        .unwrap_or(tokens.len());
    Ok(tokens[first..].join(" "))
}

/// Port of `NormalizeIdentityKey` (`src/Pencil2.Application/Teachers/TeacherNameKey.cs:80`).
pub fn normalize_identity_key(name: Option<String>) -> Result<String, String> {
    // INFALLIBLE: sorts stripped tokens by UTF-16 code units.
    let stripped = strip_title_prefix(name)?;
    let mut tokens = tokenize_name(Some(stripped))?;
    tokens.sort_by(|a, b| a.encode_utf16().cmp(b.encode_utf16()));
    Ok(tokens.join(" "))
}

/// Port of `BuildNameVariants` (`src/Pencil2.Application/Teachers/TeacherNameKey.cs:59`).
pub fn build_name_variants(name: Option<String>) -> Result<Vec<String>, String> {
    // INFALLIBLE: builds canonical, forward, and reversed variants.
    let stripped = strip_title_prefix(name)?;
    let tokens = tokenize_name(Some(stripped))?;
    if tokens.is_empty() {
        return Ok(Vec::new());
    }

    let forward = tokens.join(" ");
    let canonical = normalize_identity_key(Some(forward.clone()))?;
    let reversed = tokens.iter().rev().cloned().collect::<Vec<_>>().join(" ");

    let mut variants = Vec::with_capacity(3);
    for candidate in [canonical, forward, reversed] {
        if !variants.contains(&candidate) {
            variants.push(candidate);
        }
    }
    Ok(variants)
}
