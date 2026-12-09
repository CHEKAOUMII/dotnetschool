//! Port of the teacher-key lookup helpers.

#![forbid(unsafe_code)]

use std::collections::HashSet;

const NULL_ENTRIES: &str =
    "System.ArgumentNullException: Value cannot be null. (Parameter 'source')";

fn is_js_whitespace(code: u32) -> bool {
    matches!(code, 0x0009..=0x000D | 0x0020 | 0x00A0 | 0x1680 | 0x2000..=0x200A | 0x2028 | 0x2029 | 0x202F | 0x205F | 0x3000 | 0xFEFF)
}

fn invariant_lower(value: &str) -> String {
    value
        .chars()
        .flat_map(|ch| {
            if ch == '\u{0130}' {
                ch.to_string().chars().collect::<Vec<_>>()
            } else {
                ch.to_lowercase().collect::<Vec<_>>()
            }
        })
        .collect()
}

fn collapse_js_whitespace(value: &str) -> String {
    let mut collapsed = String::new();
    let mut pending_space = false;
    let mut has_content = false;
    for ch in value.chars() {
        if is_js_whitespace(u32::from(ch)) {
            if has_content {
                pending_space = true;
            }
            continue;
        }
        if pending_space {
            collapsed.push(' ');
            pending_space = false;
        }
        collapsed.push(ch);
        has_content = true;
    }
    collapsed
}

fn lookup_normalize(value: &str) -> String {
    let mut kept = String::new();
    for ch in invariant_lower(value).chars() {
        let code = u32::from(ch);
        if (0x0610..=0x061A).contains(&code)
            || (0x064B..=0x065F).contains(&code)
            || code == 0x0670
            || code == 0x0640
        {
            continue;
        }
        let mapped = match code {
            0x0622 | 0x0623 | 0x0625 | 0x0671 => 0x0627,
            0x0629 => 0x0647,
            0x0649 => 0x064A,
            0x0660..=0x0669 => u32::from('0') + code - 0x0660,
            _ => code,
        };
        if (0x0600..=0x06FF).contains(&mapped)
            || (u32::from('a')..=u32::from('z')).contains(&mapped)
            || (u32::from('0')..=u32::from('9')).contains(&mapped)
            || is_js_whitespace(mapped)
        {
            if let Some(ch) = char::from_u32(mapped) {
                kept.push(ch);
            }
        } else {
            kept.push(' ');
        }
    }
    collapse_js_whitespace(&kept)
}

fn normalize_name_internal(name: Option<&str>) -> String {
    let Some(name) = name.filter(|name| !name.trim().is_empty()) else {
        return String::new();
    };
    let mut normalized = lookup_normalize(name).replace(" ال", " ");
    if normalized.starts_with("ال") {
        normalized.drain(..4);
    }
    normalized
        .split_whitespace()
        .filter(|part| !part.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}

fn string_field<'a>(entry: &'a serde_json::Value, field: &str) -> Option<&'a str> {
    entry.get(field).and_then(serde_json::Value::as_str)
}

fn fields(entry: &serde_json::Value) -> Option<[String; 5]> {
    let names = [
        "TeacherName",
        "DisplayName",
        "SourceDisplayName",
        "SourceName",
    ];
    let mut values = names.map(|name| string_field(entry, name).map(str::trim));
    let key = string_field(entry, "Key")
        .unwrap_or_default()
        .replace("tafwij:", "")
        .replace('_', " ");
    Some([
        values[0].take()?.to_string(),
        values[1].take()?.to_string(),
        values[2].take()?.to_string(),
        values[3].take()?.to_string(),
        key.trim().to_string(),
    ])
}

fn push_distinct(result: &mut Vec<String>, seen: &mut HashSet<String>, key: &str) {
    if seen.insert(key.to_string()) {
        result.push(key.to_string());
    }
}

/// Port of `ResolveKeys` (`src/Pencil2.Application/Timetable/TeacherKeyResolver.cs:19`).
pub fn resolve_keys(
    entries: Option<Vec<serde_json::Value>>,
    teacher_id: Option<i64>,
    teacher_name: Option<String>,
) -> Result<Vec<String>, String> {
    let entries = entries.ok_or(NULL_ENTRIES)?;
    let list: Vec<_> = entries
        .iter()
        .filter(|entry| string_field(entry, "Key").is_some_and(|key| !key.trim().is_empty()))
        .collect();
    let target = teacher_name.as_deref().unwrap_or_default().trim();
    if matches!(teacher_id, None | Some(0)) && target.is_empty() {
        return Ok(Vec::new());
    }

    let mut seen = HashSet::new();
    let mut result = Vec::new();
    if let Some(wanted_id) = teacher_id.filter(|id| *id != 0) {
        for entry in &list {
            let entry_id = entry.get("TeacherId").and_then(serde_json::Value::as_i64);
            if entry_id == Some(wanted_id)
                && let Some(key) = string_field(entry, "Key")
            {
                push_distinct(&mut result, &mut seen, key);
            }
        }
        if !result.is_empty() {
            return Ok(result);
        }
    }
    if target.is_empty() {
        return Ok(result);
    }

    for entry in &list {
        let Some(entry_fields) = fields(entry) else {
            return Err("System.NullReferenceException: Object reference not set to an instance of an object.".into());
        };
        if entry_fields.iter().any(|field| field == target)
            && let Some(key) = string_field(entry, "Key")
        {
            push_distinct(&mut result, &mut seen, key);
        }
    }
    if !result.is_empty() {
        return Ok(result);
    }

    let normalized_target = normalize_name_internal(Some(target));
    for entry in &list {
        let Some(entry_fields) = fields(entry) else {
            return Err("System.NullReferenceException: Object reference not set to an instance of an object.".into());
        };
        if entry_fields
            .iter()
            .any(|field| normalize_name_internal(Some(field)) == normalized_target)
            && let Some(key) = string_field(entry, "Key")
        {
            push_distinct(&mut result, &mut seen, key);
        }
    }
    if !result.is_empty() {
        return Ok(result);
    }

    let ascii_target = target.to_ascii_lowercase();
    let mut seen = HashSet::new();
    for entry in list {
        let Some(entry_fields) = fields(entry) else {
            return Err("System.NullReferenceException: Object reference not set to an instance of an object.".into());
        };
        if entry_fields.iter().any(|field| {
            field.to_ascii_lowercase().contains(&ascii_target)
                || normalize_name_internal(Some(field)).contains(&normalized_target)
        }) && let Some(key) = string_field(entry, "Key")
        {
            push_distinct(&mut result, &mut seen, key);
        }
    }
    Ok(result)
}

/// Port of `NormalizeName` (`src/Pencil2.Application/Timetable/TeacherKeyResolver.cs:80`).
pub fn normalize_name(name: Option<String>) -> Result<String, String> {
    Ok(normalize_name_internal(name.as_deref()))
}

#[cfg(test)]
mod tests {
    use super::{normalize_name, resolve_keys};
    use serde_json::json;

    fn entry(key: &str, id: Option<i64>, name: &str) -> serde_json::Value {
        json!({
            "Key": key,
            "TeacherId": id,
            "TeacherName": name,
            "DisplayName": name,
            "SourceName": "",
            "SourceDisplayName": ""
        })
    }

    #[test]
    fn normalizes_arabic_diacritics_variants_and_articles() {
        assert_eq!(
            normalize_name(Some("ال محمد بن علي".into())),
            Ok("محمد بن علي".into())
        );
        assert_eq!(
            normalize_name(Some("فاطمة الزهراء".into())),
            Ok("فاطمه زهراء".into())
        );
        assert_eq!(
            normalize_name(Some("محمدّ الطَّالبي".into())),
            Ok("محمد طالبي".into())
        );
        assert_eq!(normalize_name(None), Ok(String::new()));
    }

    #[test]
    fn resolves_by_id_then_exact_normalized_and_partial_phases() {
        let entries = vec![
            entry("dbteacher:7", Some(7), "محمد الطالبي"),
            entry("tafwij:احمد_العلمي", None, "أحمد العلمي"),
        ];
        assert_eq!(
            resolve_keys(Some(entries.clone()), Some(7), Some("ignored".into())),
            Ok(vec!["dbteacher:7".into()])
        );
        assert_eq!(
            resolve_keys(Some(entries.clone()), None, Some("ال محمد الطالبي".into())),
            Ok(vec!["dbteacher:7".into()])
        );
        assert_eq!(
            resolve_keys(Some(entries), None, Some("أحمد".into())),
            Ok(vec!["tafwij:احمد_العلمي".into()])
        );
    }

    #[test]
    fn null_entries_preserve_the_original_exception() {
        let error = resolve_keys(None, None, None);
        assert!(matches!(
            error,
            Err(message) if message.starts_with("System.ArgumentNullException:")
        ));
    }
}
