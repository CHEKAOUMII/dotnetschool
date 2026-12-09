//! The Rust port of `src/Pencil2.Application/Auth/RoleCapabilities.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{
    ROLE_ADMIN as ADMIN, ROLE_ADMIN_ASSISTANT as ADMIN_ASSISTANT, ROLE_DEVELOPER as DEVELOPER,
    ROLE_EDUCATIONAL_SPECIALIST as EDUCATIONAL_SPECIALIST,
    ROLE_EXTERNAL_GUARDIAN as EXTERNAL_GUARDIAN, ROLE_INTERNAL_GUARDIAN as INTERNAL_GUARDIAN,
    ROLE_PRINCIPAL as PRINCIPAL, ROLE_SOCIAL_SPECIALIST as SOCIAL_SPECIALIST,
    ROLE_SUPERVISOR as SUPERVISOR, ROLE_TEACHER as TEACHER, ROLE_VIEWER as VIEWER,
    resolve_role as catalog_resolve_role,
};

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
const TEACHERS_LIST: u16 = P | S | EG | IG | AA | V;
const NO_TEACH: u16 = P | S | EG | IG | AA | ES | SS | V;
const ORIENT: u16 = P | S | EG | AA | ES | V;
const IMPORT: u16 = P | S | EG;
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

const PAGE_DEFAULTS: &[(&str, u16)] = &[
    ("index", ALL),
    ("students-list", ALL),
    ("students-files", ALL),
    ("students-register", REG),
    ("students-movement", REG),
    ("students-status", REG),
    ("students-orientation", ORIENT),
    ("student-profile-prototype", ALL),
    ("student-support", NO_TEACH),
    ("absence-daily", ALL),
    ("absence-students", ALL),
    ("absence-weekly", ALL),
    ("absence-analytics", ALL),
    ("absence-correspondence", CORR),
    ("grades-sheets", GRADES),
    ("periodic-grade-sheets", GRADES),
    ("exam-paper-tracking", ORIENT),
    ("class-council", ORIENT),
    ("exam-papers", 0),
    ("grades-results", GRADES),
    ("results-hub", GRADES),
    ("exams-schedule", 0),
    ("exams-rooms", 0),
    ("exams-proctors", 0),
    ("exams-tests", 0),
    ("teachers-list", TEACHERS_LIST),
    ("inspectors", IMPORT),
    ("teachers-schedule", NO_TEACH),
    ("teachers-performance", PERF),
    ("teachers-absence", TEACHERS_LIST | ES),
    ("staff-attendance", TEACHERS_LIST),
    ("staff-daily-report", TEACHERS_LIST),
    ("staff-work-certificates", TEACHERS_LIST),
    ("staff-minutes", TEACHERS_LIST),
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
    ("settings-imports", IMPORT),
    ("settings-users", 0),
    ("settings-defaults", P),
    ("app-admin", 0),
    ("settings-license", 0),
    ("settings-logs", 0),
    ("settings-sync", IMPORT),
];

fn normalize_page_id(page_id: Option<&str>) -> String {
    let trimmed = page_id.unwrap_or("").trim();
    let bytes = trimmed.as_bytes();
    let stripped = if bytes.len() >= 5 && bytes[bytes.len() - 5..].eq_ignore_ascii_case(b".html") {
        &trimmed[..trimmed.len() - 5]
    } else {
        trimmed
    };
    stripped
        .chars()
        .map(|ch| match ch {
            '\u{0130}' => '\u{0130}',
            '\u{212A}' => 'k',
            _ if ch.to_lowercase().count() == 1 => ch.to_lowercase().next().unwrap_or(ch),
            _ => ch,
        })
        .collect()
}

/// Port of `CanViewPage` (`src/Pencil2.Application/Auth/RoleCapabilities.cs:250`).
pub fn can_view_page(role: Option<String>, page_id: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: pure role resolution and case-insensitive matrix lookup.
    let resolved = catalog_resolve_role(role.as_deref());
    if resolved.eq_ignore_ascii_case(ADMIN) || resolved.eq_ignore_ascii_case(DEVELOPER) {
        return Ok(true);
    }

    let key = normalize_page_id(page_id.as_deref());
    let mask = PAGE_DEFAULTS
        .iter()
        .find(|&&(k, _)| k == key)
        .map_or(0, |&(_, m)| m);
    Ok(ROLE_ORDER
        .iter()
        .enumerate()
        .any(|(i, &r)| (mask & (1 << i)) != 0 && r.eq_ignore_ascii_case(&resolved)))
}
