//! The Rust port of `src/Pencil2.Application/Auth/Roles.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{ALLOWED_ROLES, resolve_role as catalog_resolve_role};

/// Port of `ResolveRole` (`src/Pencil2.Application/Auth/Roles.cs:52`).
pub fn resolve_role(role: Option<String>) -> Result<String, String> {
    // INFALLIBLE: pure string trim and case-insensitive alias lookup.
    Ok(catalog_resolve_role(role.as_deref()))
}

/// Port of `IsAllowed` (`src/Pencil2.Application/Auth/Roles.cs:58`).
pub fn is_allowed(role: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: resolves role and checks membership in static allowed-role table.
    let resolved = resolve_role(role)?;
    Ok(ALLOWED_ROLES.contains(&resolved.as_str()))
}
