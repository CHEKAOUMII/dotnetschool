//! The Rust port of `src/Pencil2.Application/Auth/PageAccess.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{
    ROLE_ADMIN as ADMIN, ROLE_ADMIN_ASSISTANT as ADMIN_ASSISTANT, ROLE_DEVELOPER as DEVELOPER,
    ROLE_EDUCATIONAL_SPECIALIST as EDUCATIONAL_SPECIALIST,
    ROLE_EXTERNAL_GUARDIAN as EXTERNAL_GUARDIAN, ROLE_INTERNAL_GUARDIAN as INTERNAL_GUARDIAN,
    ROLE_PRINCIPAL as PRINCIPAL, ROLE_SOCIAL_SPECIALIST as SOCIAL_SPECIALIST,
    ROLE_SUPERVISOR as SUPERVISOR, ROLE_TEACHER as TEACHER, ROLE_VIEWER as VIEWER,
    resolve_role as catalog_resolve_role,
};
use serde_json::Value;

const P: u16 = 1 << 0;
const S: u16 = 1 << 1;
const EG: u16 = 1 << 2;
const IG: u16 = 1 << 3;
const AA: u16 = 1 << 4;
const ES: u16 = 1 << 5;
const SS: u16 = 1 << 6;
const T: u16 = 1 << 7;
const V: u16 = 1 << 8;

const ALL: u16 = P | S | EG | IG | AA | ES | SS | T | V;
const REG: u16 = P | S | EG | AA;
const CORR: u16 = REG | IG;
const GRADES: u16 = P | S | EG | ES | T | V;
const NO_TEACH: u16 = P | S | EG | IG | AA | ES | SS | V;
const NO_SPEC: u16 = P | S | EG | IG | AA | V;
const PERF: u16 = P | S | EG | AA | V;

const ROLE_ORDER: [&str; 9] = [
    PRINCIPAL,
    SUPERVISOR,
    EXTERNAL_GUARDIAN,
    INTERNAL_GUARDIAN,
    ADMIN_ASSISTANT,
    EDUCATIONAL_SPECIALIST,
    SOCIAL_SPECIALIST,
    TEACHER,
    VIEWER,
];

const DEFAULTS: &[(&str, u16)] = &[
    ("index", ALL),
    ("students-list", ALL),
    ("students-files", ALL),
    ("students-register", REG),
    ("students-movement", REG),
    ("students-status", REG),
    ("students-orientation", P | S | EG | AA | ES | V),
    ("student-profile-prototype", ALL),
    ("student-support", NO_TEACH),
    ("absence-daily", ALL),
    ("absence-students", ALL),
    ("absence-weekly", ALL),
    ("absence-analytics", ALL),
    ("absence-correspondence", CORR),
    ("grades-sheets", GRADES),
    ("exam-papers", 0),
    ("grades-results", GRADES),
    ("results-hub", GRADES),
    ("exams-schedule", 0),
    ("exams-rooms", 0),
    ("exams-proctors", 0),
    ("exams-tests", 0),
    ("teachers-list", NO_SPEC),
    ("inspectors", P | S | EG),
    ("teachers-schedule", NO_TEACH),
    ("teachers-performance", PERF),
    ("teachers-absence", P | S | EG | IG | AA | ES | V),
    ("staff-attendance", NO_SPEC),
    ("staff-daily-report", NO_SPEC),
    ("timetable", ALL),
    ("timetable-teachers", NO_TEACH),
    ("timetable-students", ALL),
    ("timetable-rooms", NO_TEACH),
    ("timetable-redistribution", P | S | AA),
    ("compensation-tracking", PERF),
    ("tracking-teachers-performance", PERF),
    ("analytics", NO_TEACH),
    ("reports-forms", P | S | EG | IG | AA | ES | SS),
    ("reports-certificates", REG),
    ("reports-semester", REG | ES),
    ("settings-school", P | EG),
    ("settings-imports", P | S | EG),
    ("settings-users", P),
    ("settings-defaults", P),
    ("app-admin", 0),
    ("settings-license", 0),
    ("settings-logs", 0),
    ("settings-sync", P | S | EG),
];

fn to_lower_invariant(s: &str) -> String {
    s.chars()
        .map(|ch| match ch {
            '\u{0130}' => '\u{0130}',
            '\u{212A}' => 'k',
            _ if ch.to_lowercase().count() == 1 => ch.to_lowercase().next().unwrap_or(ch),
            _ => ch,
        })
        .collect()
}

fn overrides_map(val: Option<&Value>) -> Option<&serde_json::Map<String, Value>> {
    let obj = val?.as_object()?;
    (obj.get("$undefined").and_then(Value::as_bool) != Some(true)).then_some(obj)
}

/// Port of `NormalizePageKey` (`src/Pencil2.Application/Auth/PageAccess.cs:72`).
pub fn normalize_page_key(page_key: Option<String>) -> Result<String, String> {
    // INFALLIBLE: pure string trim, suffix strip, and invariant lowercase.
    let trimmed = page_key.as_deref().unwrap_or("").trim();
    let bytes = trimmed.as_bytes();
    let stripped = if bytes.len() >= 5 && bytes[bytes.len() - 5..].eq_ignore_ascii_case(b".html") {
        &trimmed[..trimmed.len() - 5]
    } else {
        trimmed
    };
    Ok(to_lower_invariant(stripped))
}

/// Port of `GetEffectivePageRoles` (`src/Pencil2.Application/Auth/PageAccess.cs:87`).
pub fn get_effective_page_roles(
    page_key: Option<String>,
    db_overrides: Option<Value>,
) -> Result<Vec<String>, String> {
    // INFALLIBLE: static table and override lookup.
    let key = normalize_page_key(page_key)?;
    if let Some(map) = overrides_map(db_overrides.as_ref())
        && let Some(rows) = map.get(&key).and_then(Value::as_array)
    {
        return Ok(rows
            .iter()
            .filter_map(Value::as_str)
            .map(str::to_string)
            .collect());
    }
    let mask = DEFAULTS
        .iter()
        .find(|&&(k, _)| k == key)
        .map_or(0, |&(_, m)| m);
    Ok(ROLE_ORDER
        .iter()
        .enumerate()
        .filter(|&(i, _)| (mask & (1 << i)) != 0)
        .map(|(_, &role)| role.to_string())
        .collect())
}

/// Port of `CanAccessPage` (`src/Pencil2.Application/Auth/PageAccess.cs:99`).
pub fn can_access_page(
    role: Option<String>,
    page_key: Option<String>,
    db_overrides: Option<Value>,
) -> Result<bool, String> {
    // INFALLIBLE: role resolution and effective-roles check.
    let r = catalog_resolve_role(role.as_deref());
    if r == DEVELOPER || r == ADMIN {
        return Ok(true);
    }
    Ok(get_effective_page_roles(page_key, db_overrides)?
        .iter()
        .any(|allowed| allowed == &r))
}

/// Port of `GetAllowedPages` (`src/Pencil2.Application/Auth/PageAccess.cs:112`).
pub fn get_allowed_pages(
    role: Option<String>,
    db_overrides: Option<Value>,
) -> Result<Vec<String>, String> {
    // INFALLIBLE: enumerates static DEFAULTS and optional override keys.
    let mut keys: Vec<String> = DEFAULTS.iter().map(|&(k, _)| k.to_string()).collect();
    if let Some(map) = overrides_map(db_overrides.as_ref()) {
        for k in map.keys() {
            if !keys.iter().any(|existing| existing.eq_ignore_ascii_case(k)) {
                keys.push(k.clone());
            }
        }
    }
    let r = catalog_resolve_role(role.as_deref());
    if r == DEVELOPER || r == ADMIN {
        return Ok(keys);
    }
    let mut allowed = Vec::new();
    for p in keys {
        if can_access_page(Some(r.clone()), Some(p.clone()), db_overrides.clone())? {
            allowed.push(p);
        }
    }
    Ok(allowed)
}
