//! The Rust port of `src/Pencil2.Application/Teachers/AffiliationService.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::to_upper_invariant;

/// Port of `ToStoredScopeType` (`src/Pencil2.Application/Teachers/AffiliationService.cs:41`).
pub fn to_stored_scope_type(code: Option<String>) -> Result<String, String> {
    // INFALLIBLE: pure string trim, invariant uppercasing, and constant whitelist check.
    let normalized = to_upper_invariant(code.as_deref().unwrap_or("").trim());
    let scope = if normalized.is_empty() || normalized == "E001" || normalized == "E002" {
        "teaching_assignment"
    } else {
        "institution_wide"
    };
    Ok(scope.to_string())
}
