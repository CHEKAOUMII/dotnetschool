//! The Rust port of `src/Pencil2.Application/Teachers/TeacherFunctionCatalog.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::to_upper_invariant;

const DEFAULTS: &[(&str, &str)] = &[("E001", "مدرس"), ("E002", "مدرس (فائض)"), ("E003", "إدارة")];

/// Port of `GetDefaultTitle` (`src/Pencil2.Application/Teachers/TeacherFunctionCatalog.cs:15`).
pub fn get_default_title(function_code: Option<String>) -> Result<Option<String>, String> {
    // INFALLIBLE: constant code lookup.
    let Some(raw) = function_code.filter(|s| !s.trim().is_empty()) else {
        return Ok(None);
    };
    let code = raw.trim();
    Ok(DEFAULTS
        .iter()
        .find(|&&(k, _)| k.eq_ignore_ascii_case(code))
        .map(|&(_, title)| title.to_string()))
}

/// Port of `HasCodeChanged` (`src/Pencil2.Application/Teachers/TeacherFunctionCatalog.cs:48`).
pub fn has_code_changed(
    previous_code: Option<String>,
    next_code: Option<String>,
) -> Result<bool, String> {
    // INFALLIBLE: pure trimmed ordinal-ignore-case string comparison.
    let prev = to_upper_invariant(previous_code.as_deref().unwrap_or("").trim());
    let next = to_upper_invariant(next_code.as_deref().unwrap_or("").trim());
    Ok(prev != next)
}
