//! The Rust port of `src/Pencil2.Application/Auth/CycleAccess.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{
    ROLE_ADMIN as ADMIN, ROLE_DEVELOPER as DEVELOPER, ROLE_PRINCIPAL as PRINCIPAL,
    resolve_role as catalog_resolve_role,
};

/// Port of `HasFullCycleAccess` (`src/Pencil2.Application/Auth/CycleAccess.cs:34`).
pub fn has_full_cycle_access(role: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: pure role resolution and set lookup.
    let resolved = catalog_resolve_role(role.as_deref());
    Ok(resolved == DEVELOPER || resolved == ADMIN || resolved == PRINCIPAL)
}

/// Port of `AssertCycleAuthorized` (`src/Pencil2.Application/Auth/CycleAccess.cs:80`).
pub fn assert_cycle_authorized(
    session_role: Option<String>,
    authorized_codes: Option<Vec<String>>,
    cycle_code: Option<String>,
) -> Result<String, String> {
    let normalized = cycle_code.as_deref().unwrap_or("").trim().to_string();
    if has_full_cycle_access(session_role)? {
        return Ok(normalized);
    }

    match authorized_codes {
        Some(codes) if codes.iter().any(|c| c == &normalized) => Ok(normalized),
        _ => Err(
            "Pencil2.Application.Auth.CycleAccess+CycleAccessException: ليس لديك صلاحية للعمل داخل هذا السلك"
                .to_string(),
        ),
    }
}
