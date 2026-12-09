//! Rust port of the SettingsMin exports the C# bridge could take:
//! `SchoolIdentityImageInspector.StripOptionalDataUriPrefix` and
//! `WellKnownRoles.IsStorable` (which delegates to `Roles.IsAllowed`).

#![forbid(unsafe_code)]

const DATA_PREFIX: &str = "data:";
const BASE64_MARKER: &str = ";base64,";

/// `Roles.AllowedRoles` in `Pencil2.Application.Auth`. `developer` is not stored.
fn is_allowed_slug(role: &str) -> bool {
    let roles = [
        "admin",
        "principal",
        "supervisor",
        "external-guardian",
        "internal-guardian",
        "admin-assistant",
        "educational-specialist",
        "social-specialist",
        "teacher",
        "viewer",
    ];
    roles.contains(&role)
}

/// Port of `StripOptionalDataUriPrefix`
/// (`src/Pencil2.Application/SettingsMin/SchoolIdentityImageInspector.cs:100`).
///
/// A null or empty value becomes `""`. A value that starts with `data:`
/// (ordinal, case-insensitive) and contains `;base64,` (same comparison)
/// loses that prefix through the first marker. Anything else is returned
/// unchanged, including surrounding spaces.
pub fn strip_optional_data_uri_prefix(value: Option<String>) -> Result<String, String> {
    let Some(value) = value else {
        return Ok(String::new());
    };
    if value.is_empty() || !starts_with_ascii_ignore_case(&value, DATA_PREFIX) {
        return Ok(value);
    }
    match find_ascii_ignore_case(&value, BASE64_MARKER) {
        Some(index) => Ok(value[index + BASE64_MARKER.len()..].to_string()),
        None => Ok(value),
    }
}

/// Port of `IsStorable` (`src/Pencil2.Application/SettingsMin/UserAdmin.cs:37`).
///
/// Null becomes `""`. .NET `Trim` drops both ends, then `director` / `staff`
/// (ordinal, case-insensitive) become `principal`. The stored slug must then
/// match exactly, so `Admin` and `developer` are not storable.
pub fn is_storable(role: Option<String>) -> Result<bool, String> {
    let raw = role.as_deref().unwrap_or_default();
    Ok(is_allowed_slug(resolve_role(raw)))
}

fn resolve_role(role: &str) -> &str {
    // `trim` uses Unicode White_Space, the same set as `char.IsWhiteSpace`.
    let trimmed = role.trim();
    if eq_ascii_ignore_case(trimmed, "director") || eq_ascii_ignore_case(trimmed, "staff") {
        "principal"
    } else {
        trimmed
    }
}

fn starts_with_ascii_ignore_case(haystack: &str, prefix: &str) -> bool {
    let bytes = haystack.as_bytes();
    let prefix = prefix.as_bytes();
    bytes.len() >= prefix.len() && bytes[..prefix.len()].eq_ignore_ascii_case(prefix)
}

fn find_ascii_ignore_case(haystack: &str, needle: &str) -> Option<usize> {
    let needle = needle.as_bytes();
    if needle.is_empty() {
        return None;
    }
    haystack
        .as_bytes()
        .windows(needle.len())
        .position(|window| window.eq_ignore_ascii_case(needle))
}

fn eq_ascii_ignore_case(left: &str, right: &str) -> bool {
    left.as_bytes().eq_ignore_ascii_case(right.as_bytes())
}

#[cfg(test)]
mod tests {
    use super::{is_storable, strip_optional_data_uri_prefix};

    #[test]
    fn strips_optional_data_uri_prefix() {
        let cases = [
            (None, ""),
            (Some(""), ""),
            (Some("ABC"), "ABC"),
            (Some("data:image/png;base64,ABC"), "ABC"),
            (Some("DATA:image/jpeg;BASE64,XYZ"), "XYZ"),
            (
                Some("data:text/plain,no-base64"),
                "data:text/plain,no-base64",
            ),
            (Some("data:image/png;base64,"), ""),
            (
                Some("  data:image/png;base64,ABC"),
                "  data:image/png;base64,ABC",
            ),
            (Some(";base64,ABC"), ";base64,ABC"),
            (
                Some("data:image/png; base64,ABC"),
                "data:image/png; base64,ABC",
            ),
            (Some("data:image/png;base64,ABC "), "ABC "),
            (
                Some("data:image/png;base64,ABC;base64,MORE"),
                "ABC;base64,MORE",
            ),
            (Some("dAta:application/octet-stream;BaSe64,AA=="), "AA=="),
            (Some("   "), "   "),
        ];
        for (input, expected) in cases {
            let got = strip_optional_data_uri_prefix(input.map(str::to_string));
            assert_eq!(got, Ok(expected.to_string()), "{input:?}");
        }
    }

    #[test]
    fn role_is_storable_after_trim_and_alias() {
        let cases = [
            (None, false),
            (Some(""), false),
            (Some("admin"), true),
            (Some("Admin"), false),
            (Some("ADMIN"), false),
            (Some("director"), true),
            (Some("DIRECTOR"), true),
            (Some("Director"), true),
            (Some("staff"), true),
            (Some("STAFF"), true),
            (Some(" teacher "), true),
            (Some("developer"), false),
            (Some("Developer"), false),
            (Some("  director  "), true),
            (Some("\tteacher\t"), true),
            (Some("principal\n"), true),
            (Some("  "), false),
            (Some("dir ector"), false),
            (Some("Teacher"), false),
            (Some("VIEWER"), false),
            (Some("viewer"), true),
            (Some(" admin"), true),
            (Some("supervisor"), true),
            (Some("external-guardian"), true),
            (Some("internal-guardian"), true),
            (Some("admin-assistant"), true),
            (Some("educational-specialist"), true),
            (Some("social-specialist"), true),
            (Some("\u{00A0}teacher"), true),
        ];
        for (input, expected) in cases {
            let got = is_storable(input.map(str::to_string));
            assert_eq!(got, Ok(expected), "{input:?}");
        }
    }
}
