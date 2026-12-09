//! The Rust port of `src/Pencil2.Application/ImportCenter/NotesCc/NotesCcMetadata.cs`.

#![forbid(unsafe_code)]

use serde_json::{Map, Value, json};
use unicode_general_category::{GeneralCategory, get_general_category};

const MARKERS: &str = "massar.markers";
const HEADERS: &str = "massar.assessmentHeaders";

fn is_dotnet_ws(c: char) -> bool {
    matches!(
        get_general_category(c),
        GeneralCategory::SpaceSeparator
            | GeneralCategory::LineSeparator
            | GeneralCategory::ParagraphSeparator
    ) || matches!(
        c,
        '\u{0009}' | '\u{000A}' | '\u{000B}' | '\u{000C}' | '\u{000D}' | '\u{0085}'
    )
}

fn is_null_or_white(value: &str) -> bool {
    value.chars().all(is_dotnet_ws)
}

fn upper_invariant(value: &str) -> String {
    let mut out = String::with_capacity(value.len());
    for c in value.chars() {
        // Invariant simple uppercase: ß and dotless ı are unchanged. Rust expands both.
        if matches!(c, '\u{00DF}' | '\u{0131}') {
            out.push(c);
            continue;
        }
        let mut chars = c.to_uppercase();
        match chars.next() {
            None => out.push(c),
            Some(first) => {
                out.push(first);
                for extra in chars {
                    out.push(extra);
                }
            }
        }
    }
    out
}

fn arg_null(name: &str) -> String {
    format!("System.ArgumentNullException: Value cannot be null. (Parameter '{name}')")
}

fn json_type(detail: &str) -> String {
    format!("System.Text.Json.JsonException: {detail}")
}

/// `ParsePairs`: split on `;`, then on the first `:`.
fn parse_pairs_str(text: Option<&str>) -> Vec<(String, String)> {
    let Some(text) = text else {
        return Vec::new();
    };
    if is_null_or_white(text) {
        return Vec::new();
    }
    let mut pairs = Vec::new();
    for segment in text.split(';') {
        if segment.is_empty() {
            continue;
        }
        let Some(separator) = segment.find(':') else {
            continue;
        };
        if separator == 0 {
            continue;
        }
        let column = upper_invariant(segment[..separator].trim());
        let value = segment[separator + 1..].trim();
        if !column.is_empty() && !value.is_empty() {
            pairs.push((column, value.to_string()));
        }
    }
    pairs
}

fn as_object(metadata: &Value) -> Result<&Map<String, Value>, String> {
    match metadata {
        Value::Null => Err(arg_null("metadata")),
        Value::Object(map) => Ok(map),
        _ => Err(json_type(
            "The JSON value could not be converted to a dictionary.",
        )),
    }
}

fn string_field(map: &Map<String, Value>, key: &str) -> Result<Option<String>, String> {
    match map.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(Value::String(text)) => {
            if is_null_or_white(text) {
                Ok(None)
            } else {
                Ok(Some(text.trim().to_string()))
            }
        }
        Some(_) => Err(json_type(
            "The JSON value could not be converted to System.String.",
        )),
    }
}

fn starts_massar(key: &str) -> bool {
    let prefix = "massar.";
    let mut keys = key.chars();
    for expected in prefix.chars() {
        let Some(got) = keys.next() else {
            return false;
        };
        if !got.eq_ignore_ascii_case(&expected) {
            return false;
        }
    }
    true
}

/// Port of `IsNotesCc` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcMetadata.cs:13`).
pub fn is_notes_cc(metadata: Option<serde_json::Value>) -> Result<bool, String> {
    let Some(metadata) = metadata else {
        return Ok(false);
    };
    if metadata.is_null() {
        return Ok(false);
    }
    let map = as_object(&metadata)?;
    Ok(map.keys().any(|key| starts_massar(key)))
}

/// Port of `ReadAssessmentColumns` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcMetadata.cs:21`).
pub fn read_assessment_columns(
    metadata: serde_json::Value,
) -> Result<Vec<serde_json::Value>, String> {
    let map = as_object(&metadata)?;
    let markers = parse_pairs_str(string_field(map, MARKERS)?.as_deref());
    if markers.is_empty() {
        return Ok(Vec::new());
    }
    let mut headers: Vec<(String, String)> = Vec::new();
    for (column, value) in parse_pairs_str(string_field(map, HEADERS)?.as_deref()) {
        if !headers
            .iter()
            .any(|(key, _)| key.eq_ignore_ascii_case(&column))
        {
            headers.push((column, value));
        }
    }
    let mut columns = Vec::new();
    let mut seen = Vec::new();
    for (column, marker) in markers {
        if seen
            .iter()
            .any(|key: &String| key.eq_ignore_ascii_case(&column))
        {
            continue;
        }
        let header = headers
            .iter()
            .find(|(key, _)| key.eq_ignore_ascii_case(&column))
            .map(|(_, value)| Value::String(value.clone()))
            .unwrap_or(Value::Null);
        seen.push(column.clone());
        columns.push(json!({
            "Column": column,
            "Marker": marker,
            "Header": header,
        }));
    }
    Ok(columns)
}

/// Port of `ParsePairs` (`src/Pencil2.Application/ImportCenter/NotesCc/NotesCcMetadata.cs:59`).
pub fn parse_pairs(text: Option<String>) -> Result<Vec<serde_json::Value>, String> {
    Ok(parse_pairs_str(text.as_deref())
        .into_iter()
        .map(|(column, value)| json!([column, value]))
        .collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn notescc_prefix_is_case_insensitive_and_marker_keys_are_not() {
        let massar = serde_json::json!({"Massar.subjectCode": "#0019#"});
        assert!(is_notes_cc(Some(massar)).unwrap());
        assert!(!is_notes_cc(Some(serde_json::json!({}))).unwrap());
        assert!(!is_notes_cc(None).unwrap());
        let columns = read_assessment_columns(serde_json::json!({
            "Massar.markers": "G:#1#"
        }))
        .unwrap();
        assert!(columns.is_empty());
    }

    #[test]
    fn duplicate_columns_keep_the_first_marker_and_header() {
        let columns = read_assessment_columns(serde_json::json!({
            "massar.markers": "G:#1#;g:#2#",
            "massar.assessmentHeaders": "g:الفرض الأول;G:الفرض الثاني"
        }))
        .unwrap();
        assert_eq!(columns.len(), 1);
        assert_eq!(columns[0]["Column"], "G");
        assert_eq!(columns[0]["Marker"], "#1#");
        assert_eq!(columns[0]["Header"], "الفرض الأول");
    }

    #[test]
    fn arabic_semicolon_is_not_a_separator() {
        let pairs = parse_pairs(Some("G:#1#؛I:#2#".to_string())).unwrap();
        assert_eq!(pairs.len(), 1);
        assert_eq!(pairs[0][1], "#1#؛I:#2#");
    }
}
